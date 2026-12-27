using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using unsafe Formula = delegate* unmanaged<nint, nint, nint, nint>;

namespace Performance;

/// <summary>
/// Scripted value formulas (a base, then each node's trigger, multiplier and addend, in fixed point of 100000)
/// evaluated from generated code instead of the game's loop over their nodes. A formula without nodes gives its base
/// at once; one met sixteen times is compiled once, its constant multipliers and addends folded into the code, under
/// the scope guard the game constructs and destroys around the nodes. The code gives what the game's function gives.
/// </summary>
internal static unsafe class FormulaJit
{
    [Function(CallingConventions.Microsoft)] internal delegate nint EvalFn(nint formula, nint outValue, nint scope);

    /// <summary>A formula's place in the table. 1 in <see cref="Code"/> means it cannot be compiled.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Slot
    {
        internal nint Code, Formula, Nodes;
        internal long Base;
        internal ulong Print;
        internal int Count;
        internal Sample Guard;
    }

    /// <summary>What tells a formula's node array apart between two evaluations: its first, its middle and its last node.</summary>
    internal struct Sample { internal nint At; internal int Count, Version; internal ulong Hash; }

    private struct Node
    {
        internal nint At, Trigger, Multiply, Add;
        internal long MultiplyConstant, AddConstant;
        internal bool ConstantMultiply, ConstantAdd;
    }

    private const int Slots = 4096, Hot = 16, MostNodes = 64;
    private const long Scale = 100000, Magic = unchecked((long)0x29F16B11C6D1E109);
    private const ulong Golden = 0x9E3779B97F4A7C15, FnvBasis = 0xCBF29CE484222325;

    private static readonly Slot[] _slots = new Slot[Slots];
    private static readonly ushort[] _hot = new ushort[Slots];
    private static readonly Lock Gate = new();
    private static JitLayout _game = null!;
    private static IHook<EvalFn>? _hook;

    /// <summary>Installs the compiled formulas: what fails is logged and off.</summary>
    internal static void Install(Logger log) =>
        Part.Try(log, "compiled formulas", () =>
        {
            _game = JitLayout.ForFormulas();
            _hook = Patches.Hook<EvalFn>(_game.FormulaEvaluation, Evaluate);
        });

    /// <summary>Another game world is loaded: everything compiled for the old one is forgotten.</summary>
    internal static void Forget() => Array.Clear(_slots);

    private static nint Evaluate(nint formula, nint outValue, nint scope)
    {
        var count = *(int*)(formula + 0x2C);
        if (count == 0)
        {
            *(long*)outValue = *(long*)(formula + 0x18);
            return outValue;
        }
        // Left to the game: a formula built on the stack, one met inside a meta trigger or while the compiled code is being forgotten.
        if (TriggerJit.OnStack(formula) || TriggerJit.InMeta || TriggerJit.Resetting) return _hook!.OriginalFunction(formula, outValue, scope);
        var nodes = *(nint*)(formula + 0x20);
        ref var slot = ref _slots[Place(formula)];
        var code = Volatile.Read(ref slot.Code);
        if (code > 1 && Holds(in slot, formula, count, nodes) && Same(slot.Guard, nodes, count)) return ((Formula)code)(formula, outValue, scope);
        return code == 0 ? Meet(formula, outValue, scope) : _hook!.OriginalFunction(formula, outValue, scope);
    }

    /// <summary>
    /// A formula met sixteen times is compiled into its place; when the compile lands and its nodes are still the
    /// same, its code runs at once. Until then, and when it cannot be compiled, the game's function runs.
    /// </summary>
    private static nint Meet(nint formula, nint outValue, nint scope)
    {
        var index = Place(formula);
        ref var slot = ref _slots[index];
        if (_hot[index] >= Hot || ++_hot[index] != Hot) return _hook!.OriginalFunction(formula, outValue, scope);
        lock (Gate)
        {
            if (Volatile.Read(ref slot.Code) != 0) return _hook!.OriginalFunction(formula, outValue, scope);
            var nodes = *(nint*)(formula + 0x20);
            var count = *(int*)(formula + 0x2C);
            var code = Generate(formula);
            if (code != 0)
            {
                slot.Formula = formula;
                slot.Base = *(long*)(formula + 0x18);
                slot.Nodes = nodes;
                slot.Print = Print(nodes, count);
                slot.Count = count;
                Capture(ref slot.Guard, nodes, count);
            }
            Volatile.Write(ref slot.Code, code != 0 ? code : 1);
        }
        var now = Volatile.Read(ref slot.Code);
        var parts = *(nint*)(formula + 0x20);
        var partCount = *(int*)(formula + 0x2C);
        if (now > 1 && slot.Formula == formula && slot.Count == partCount && slot.Base == *(long*)(formula + 0x18) && slot.Nodes == parts
            && parts >= 0x10000 && Print(parts, partCount) == slot.Print)
            return ((Formula)now)(formula, outValue, scope);
        return _hook!.OriginalFunction(formula, outValue, scope);
    }

    /// <summary>Whether the place holds this formula: same object, same base, same node array, same node count.</summary>
    private static bool Holds(in Slot slot, nint formula, int count, nint nodes) =>
        slot.Formula == formula && slot.Count == count && slot.Base == *(long*)(formula + 0x18) && slot.Nodes == nodes && nodes >= 0x10000;

    /// <summary>The place a formula's slot is, by its address.</summary>
    internal static int Place(nint formula) => (int)((((ulong)formula >> 4) * Golden) >> 52) & (Slots - 1);

    /// <summary>Over the formula's nodes: each one's address, kind, and what a constant multiplier or addend says. 0 when a node is unusable.</summary>
    internal static ulong Print(nint nodes, int count)
    {
        var h = FnvBasis ^ (ulong)(uint)count;
        for (var i = 0; i < count; i++)
        {
            var node = *(nint*)(nodes + i * 8);
            h = Mix(h, (ulong)node);
            if (node < 0x10000) return 0;
            h = Mix(h, (ulong)*(nint*)node);
            var multiply = node + 0x58;
            var add = node + 0x128;
            var constant = (*(byte*)(multiply + 9) != 0 ? 2UL : 0) | (*(byte*)(add + 9) != 0 ? 1UL : 0);
            h = Mix(h, constant);
            if (*(byte*)(multiply + 9) != 0) h = Mix(h, (ulong)*(long*)(multiply + 0x40));
            if (*(byte*)(add + 9) != 0) h = Mix(h, (ulong)*(long*)(add + 0x40));
        }
        return h != 0 ? h : 1;
    }

    private static ulong Mix(ulong h, ulong value) => h ^ (value + Golden + (h << 6) + (h >> 2));

    /// <summary>Remembers the formula's nodes by the first, the middle and the last one.</summary>
    internal static void Capture(ref Sample sample, nint nodes, int count)
    {
        sample.At = nodes;
        sample.Count = count;
        sample.Version = count;
        sample.Hash = Look(nodes, count);
    }

    /// <summary>Whether the nodes remembered are still these: the same array, and the same three nodes in it.</summary>
    internal static bool Same(Sample sample, nint nodes, int count) =>
        sample.At == nodes && sample.Count == count && sample.Version == count && sample.Hash == Look(nodes, count);

    private static ulong Look(nint nodes, int count)
    {
        if (nodes == 0 || count == 0) return 0;
        var first = (ulong)*(nint*)nodes;
        var middle = (ulong)*(nint*)(nodes + (count >> 1) * 8);
        var last = (ulong)*(nint*)(nodes + (count - 1) * 8);
        var h = first ^ (middle * Golden) ^ (last * 0xBF58476D1CE4E5B9) ^ (ulong)(uint)count;
        h ^= h >> 30;
        h *= 0xBF58476D1CE4E5B9;
        h ^= h >> 27;
        h *= 0x94D049BB133111EB;
        return h ^ (h >> 31);
    }

    // ---- the code ----

    /// <summary>
    /// Makes the code that evaluates the formula: the base, then each node under the scope guard: its trigger asked,
    /// the value multiplied by the node's multiplier over 100000 (the game's own arithmetic), its addend added; it
    /// ends early when the value is 0. The address to call as (formula, out, scope) -> out, or 0 when it cannot be made.
    /// </summary>
    private static nint Generate(nint formula)
    {
        var nodes = *(nint*)(formula + 0x20);
        var count = *(int*)(formula + 0x2C);
        if (count < 0 || count > MostNodes || nodes < 0x10000) return 0;
        Span<Node> plan = stackalloc Node[MostNodes];
        var scale = false;
        var evaluate = false;
        for (var i = 0; i < count; i++)
        {
            var node = *(nint*)(nodes + i * 8);
            if (node < 0x10000) return 0;
            var vtable = *(nint*)node;
            if (vtable < 0x10000) return 0;
            var trigger = *(nint*)(vtable + 0x18);
            if (trigger < 0x10000 || !Host(trigger)) return 0;
            var multiply = node + 0x58;
            var add = node + 0x128;
            plan[i] = new Node
            {
                At = node, Trigger = trigger, Multiply = multiply, Add = add,
                ConstantMultiply = *(byte*)(multiply + 9) != 0, MultiplyConstant = *(long*)(multiply + 0x40),
                ConstantAdd = *(byte*)(add + 9) != 0, AddConstant = *(long*)(add + 0x40),
            };
            scale |= !plan[i].ConstantMultiply || plan[i].MultiplyConstant is not 0 and not Scale;
            evaluate |= !plan[i].ConstantMultiply || !plan[i].ConstantAdd;
        }
        if (evaluate && _game.ScriptedValue == 0) return 0;

        var a = new X64Writer();
        var exit = a.Label();
        // endbr64; push rbx, rbp, rsi, rdi, r12; sub rsp,50: rdi the out value, rbp the scope, r12 the value so far.
        a.Emit(0xF3, 0x0F, 0x1E, 0xFA, 0x53, 0x55, 0x56, 0x57, 0x41, 0x54, 0x48, 0x83, 0xEC, 0x50, 0x48, 0x89, 0xD7, 0x4C, 0x89, 0xC5);
        a.Load(Reg.R12, *(long*)(formula + 0x18));
        if (scale) a.Load(Reg.Rbx, Magic);
        if (evaluate) a.Load(Reg.Rsi, _game.ScriptedValue);
        if (_game.ScopeGuardConstructor != 0)
        {
            a.Emit(0x48, 0x8D, 0x4C, 0x24, 0x30, 0x48, 0x89, 0xEA, 0x45, 0x31, 0xC0); // lea rcx,[rsp+30h]; mov rdx,rbp; xor r8d,r8d
            a.Load(Reg.Rax, _game.ScopeGuardConstructor);
            a.Call(Reg.Rax);
        }
        for (var i = 0; i < count; i++)
        {
            var node = plan[i];
            var skip = node.Trigger != 0 ? a.Label() : -1;
            if (node.Trigger != 0)
            {
                a.Load(Reg.Rcx, node.At);
                a.Emit(0x48, 0x89, 0xEA);
                a.Load(Reg.Rax, node.Trigger);
                a.Call(Reg.Rax);
                a.TestAl();
                a.JumpIf(Cc.Equal, skip);
            }
            if (node.ConstantMultiply)
            {
                if (node.MultiplyConstant == 0) a.Emit(0x45, 0x31, 0xE4);                 // xor r12d,r12d
                else if (node.MultiplyConstant != Scale) { a.Load(Reg.Rcx, node.MultiplyConstant); Multiply(a); }
            }
            else
            {
                Ask(a, node.Multiply);
                a.Emit(0x48, 0x8B, 0x4C, 0x24, 0x28);                                     // mov rcx,[rsp+28h]
                Multiply(a);
            }
            var last = i + 1 == count;
            if (node.ConstantAdd)
            {
                if (node.AddConstant == 0) a.Emit(0x4D, 0x85, 0xE4);                      // test r12,r12
                else if (node.AddConstant is >= int.MinValue and <= int.MaxValue) { a.Emit(0x49, 0x81, 0xC4); a.Int32((int)node.AddConstant); }
                else { a.Load(Reg.Rax, node.AddConstant); a.Emit(0x49, 0x01, 0xC4); }
            }
            else
            {
                Ask(a, node.Add);
                a.Emit(0x4C, 0x03, 0x64, 0x24, 0x28);                                     // add r12,[rsp+28h]
            }
            if (!last)
            {
                if (node.ConstantAdd && node.AddConstant == 0) { }                          // the test above left the flags
                else a.Emit(0x4D, 0x85, 0xE4);
                a.JumpIf(Cc.Equal, exit);
            }
            if (skip >= 0) a.Bind(skip);
        }
        a.Bind(exit);
        a.Emit(0x4C, 0x89, 0x27);                                                          // mov [rdi],r12
        if (_game.ScopeGuardDestructor != 0)
        {
            a.Emit(0x48, 0x8D, 0x4C, 0x24, 0x30);
            a.Load(Reg.Rax, _game.ScopeGuardDestructor);
            a.Call(Reg.Rax);
        }
        a.Emit(0x48, 0x89, 0xF8, 0x48, 0x83, 0xC4, 0x50, 0x41, 0x5C, 0x5F, 0x5E, 0x5D, 0x5B, 0xC3);
        var code = a.Finish();
        return code == null ? 0 : JitCode.Commit(code, Frame.Formula);
    }

    /// <summary>Asks a scripted value (rcx) for the scope (rbp, as r8), its answer at [rsp+28].</summary>
    private static void Ask(X64Writer a, nint value)
    {
        a.Load(Reg.Rcx, value);
        a.Emit(0x48, 0x8D, 0x54, 0x24, 0x28, 0x49, 0x89, 0xE8, 0x45, 0x31, 0xC9, 0xC6, 0x44, 0x24, 0x20, 0x00);
        a.Call(Reg.Rsi);
    }

    // r12 = r12 * rcx / 100000, with the game's own arithmetic (the product in 64 bits, then the division by a multiplication).
    private static void Multiply(X64Writer a) =>
        a.Emit(0x48, 0x89, 0xC8, 0x49, 0x0F, 0xAF, 0xC4, 0x48, 0xF7, 0xEB, 0x48, 0xC1, 0xFA, 0x0E, 0x48, 0x89, 0xD0, 0x48, 0xC1, 0xE8, 0x3F, 0x48, 0x03, 0xD0, 0x49, 0x89, 0xD4);

    private static bool Host(nint code) => code >= 0x10000 && (JitCode.IsExecuteRead(code) || Image.Game.InCode(code, 1));

    /// <summary>Compiles with the layout given: what the tests do with made-up formulas.</summary>
    internal static nint GenerateFor(JitLayout game, nint formula)
    {
        _game = game;
        return Generate(formula);
    }
}
