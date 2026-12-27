using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A compiled formula on made-up nodes: the base, then each node's trigger, multiplier and addend in fixed point
/// of 100000, with constants folded and the scope guard made and unmade around it, and an early end at zero.
/// </summary>
public unsafe class FormulaJitTests
{
    private static readonly nint Answer = JitCode.Commit([0x0F, 0xB6, 0x41, 0x20, 0xC3], Frame.Leaf);   // movzx eax,byte [rcx+20h]; ret

    private static nint Counter() => (nint)NativeMemory.AllocZeroed(8);

    /// <summary>A stub that counts its calls at <paramref name="counter"/> and answers <paramref name="answer"/>.</summary>
    private static nint Counting(nint counter, byte answer)
    {
        var w = new X64Writer();
        w.Emit(0x48, 0xB8);
        w.Int64(counter);
        w.Emit(0x48, 0xFF, 0x00);                 // inc qword [rax]
        w.Load(Reg.Rax, answer);
        w.Emit(0xC3);
        return JitCode.Commit(w.Finish()!, Frame.Leaf);
    }

    /// <summary>A scripted value's evaluation (value, out, scope, a4, a5): counts its calls and gives the value's +0x40.</summary>
    private static nint Evaluation(nint counter)
    {
        var w = new X64Writer();
        w.Emit(0x48, 0xB8);
        w.Int64(counter);
        w.Emit(0x48, 0xFF, 0x00);
        w.Emit(0x48, 0x8B, 0x41, 0x40, 0x48, 0x89, 0x02, 0x48, 0x89, 0xD0, 0xC3);   // mov rax,[rcx+40h]; mov [rdx],rax; mov rax,rdx; ret
        return JitCode.Commit(w.Finish()!, Frame.Leaf);
    }

    // A made-up node in unmanaged memory: 0x100 bytes of vtable, then the object with its multiplier at +0x58 and
    // its addend at +0x128, each a scripted value (constant flag at +9, value at +0x40).
    private sealed class Node : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x300);
        internal readonly nint Address, Vtable;

        internal Node(nint trigger)
        {
            (Vtable, Address) = (_memory, _memory + 0x100);
            *(nint*)Address = Vtable;
            *(nint*)(Vtable + 0x18) = trigger;
        }

        internal byte Answer { get => *(byte*)(Address + 0x20); set => *(byte*)(Address + 0x20) = value; }
        internal long Multiply { set { *(byte*)(Address + 0x58 + 9) = 1; *(long*)(Address + 0x58 + 0x40) = value; } }
        internal long Add { set { *(byte*)(Address + 0x128 + 9) = 1; *(long*)(Address + 0x128 + 0x40) = value; } }

        /// <summary>An addend asked for at run time: the mock evaluation gives <paramref name="value"/>.</summary>
        internal void AskAdd(long value)
        {
            *(byte*)(Address + 0x128 + 9) = 0;
            *(long*)(Address + 0x128 + 0x40) = value;
        }

        public void Dispose() => NativeMemory.Free((void*)_memory);
    }

    // A made-up formula: its base at +0x18, its node array at +0x20, their count at +0x2C.
    private sealed class MadeUpFormula : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x100);
        private readonly nint _nodes;
        internal readonly nint Address;

        internal MadeUpFormula(long basis, params Node[] nodes)
        {
            Address = _memory + 0x40;
            _nodes = (nint)NativeMemory.AllocZeroed((nuint)(nodes.Length * 8));
            for (var i = 0; i < nodes.Length; i++) *(nint*)(_nodes + i * 8) = nodes[i].Address;
            *(long*)(Address + 0x18) = basis;
            *(nint*)(Address + 0x20) = _nodes;
            *(int*)(Address + 0x2C) = nodes.Length;
        }

        public void Dispose()
        {
            NativeMemory.Free((void*)_memory);
            NativeMemory.Free((void*)_nodes);
        }
    }

    private static long Run(JitLayout game, MadeUpFormula formula)
    {
        var code = FormulaJit.GenerateFor(game, formula.Address);
        Assert.NotEqual(0, code);
        Assert.True(JitCode.IsExecuteRead(code));
        long value = -1;
        var returned = ((delegate* unmanaged<nint, nint, nint, nint>)code)(formula.Address, (nint)(long)&value, 0);
        Assert.Equal((nint)(long)&value, returned);
        return value;
    }

    [Fact]
    public void TheNodesAreAppliedInOrderWithTheirConstantsFolded()
    {
        var evaluations = Counter();
        var made = Counter();
        var unmade = Counter();
        var game = new JitLayout { ScriptedValue = Evaluation(evaluations), ScopeGuardConstructor = Counting(made, 1), ScopeGuardDestructor = Counting(unmade, 1) };
        using var n0 = new Node(Answer) { Answer = 1, Multiply = 150_000, Add = -50_000 };
        using var n1 = new Node(Answer) { Answer = 0, Multiply = 0, Add = 999_999 };     // its trigger fails: skipped
        using var n2 = new Node(Answer) { Answer = 1, Multiply = 100_000, Add = 0 };     // times one, adds nothing
        using var formula = new MadeUpFormula(200_000, n0, n1, n2);
        Assert.Equal(250_000, Run(game, formula));                                         // 200000 * 1.5 - 50000
        Assert.Equal(0UL, *(ulong*)evaluations);
        Assert.Equal(1UL, *(ulong*)made);
        Assert.Equal(1UL, *(ulong*)unmade);
    }

    [Fact]
    public void AnAddendAskedForRunsThroughTheScriptedValuesEvaluation()
    {
        var evaluations = Counter();
        var game = new JitLayout { ScriptedValue = Evaluation(evaluations) };
        using var n0 = new Node(Answer) { Answer = 1, Multiply = 100_000, Add = 0 };
        n0.AskAdd(75_000);
        using var formula = new MadeUpFormula(100_000, n0);
        Assert.Equal(175_000, Run(game, formula));
        Assert.Equal(1UL, *(ulong*)evaluations);
    }

    [Fact]
    public void AValueOfZeroEndsTheFormulaEarly()
    {
        var evaluations = Counter();
        var asked = Counter();
        var game = new JitLayout { ScriptedValue = Evaluation(evaluations) };
        using var n0 = new Node(Answer) { Answer = 1, Multiply = 0, Add = 0 };           // times zero: nothing is left
        using var n1 = new Node(Counting(asked, 1)) { Multiply = 100_000, Add = 123_456 };
        using var formula = new MadeUpFormula(500_000, n0, n1);
        Assert.Equal(0, Run(game, formula));
        Assert.Equal(0UL, *(ulong*)asked);                                                // the second node's trigger: never asked
    }

    [Fact]
    public void NodesAreToldApartByTheirArrayAndItsEnds()
    {
        using var a = new Node(Answer) { Multiply = 100_000, Add = 1 };
        using var b = new Node(Answer) { Multiply = 100_000, Add = 2 };
        using var c = new Node(Answer) { Multiply = 100_000, Add = 3 };
        using var formula = new MadeUpFormula(1, a, b, c);
        var nodes = *(nint*)(formula.Address + 0x20);
        var print = FormulaJit.Print(nodes, 3);
        Assert.NotEqual(0UL, print);
        Assert.Equal(print, FormulaJit.Print(nodes, 3));
        a.Add = 7;                                                                        // a constant changed: another print
        Assert.NotEqual(print, FormulaJit.Print(nodes, 3));
        FormulaJit.Sample sample = default;
        FormulaJit.Capture(ref sample, nodes, 3);
        Assert.True(FormulaJit.Same(sample, nodes, 3));
        *(nint*)(nodes + 8) = c.Address;                                                  // the middle node: another array
        Assert.False(FormulaJit.Same(sample, nodes, 3));
        Assert.InRange(FormulaJit.Place(formula.Address), 0, 4095);
    }
}
