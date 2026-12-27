using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// Compiled and, nor and or triggers on made-up triggers whose leaves answer from a byte: the generated code gives
/// what the game's loop gives, nested blocks are unrolled, a scripted trigger is its inner trigger, and a read-only
/// leaf asked twice is asked once.
/// </summary>
public unsafe class TriggerJitTests
{
    private static readonly nint Never = Stub(0x32, 0xC0, 0xC3);                 // xor al,al; ret
    private static readonly nint AnyScope = Stub(0x33, 0xC0, 0xC3);             // xor eax,eax; ret
    private static readonly nint Answer = Stub(0x0F, 0xB6, 0x41, 0x20, 0xC3);   // movzx eax,byte [rcx+20h]; ret

    private static nint Stub(params byte[] code) => JitCode.Commit(code, Frame.Leaf);

    /// <summary>A leaf's evaluation that counts its calls at <paramref name="counter"/>, then answers from the byte at +0x20.</summary>
    private static nint Counting(nint counter)
    {
        var w = new X64Writer();
        w.Emit(0x48, 0xB8);
        w.Int64(counter);
        w.Emit(0x48, 0xFF, 0x00);                                           // inc qword [rax]
        w.Emit(0x0F, 0xB6, 0x41, 0x20, 0xC3);
        return JitCode.Commit(w.Finish()!, Frame.Leaf);
    }

    // A made-up trigger in unmanaged memory: 0x100 bytes of vtable, then the object. A leaf answers from its byte at
    // +0x20; a block lists its parts (+8, their count at +0x14).
    private sealed class Trigger : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x200);
        private nint _parts;
        internal readonly nint Address, Vtable;

        internal Trigger(nint slot2, nint slot3, nint slot14, nint slot22)
        {
            (Vtable, Address) = (_memory, _memory + 0x100);
            *(nint*)Address = Vtable;
            *(nint*)(Vtable + 0x10) = slot2;
            *(nint*)(Vtable + 0x18) = slot3;
            *(nint*)(Vtable + 0x70) = slot14;
            *(nint*)(Vtable + 0xB0) = slot22;
        }

        /// <summary>Another trigger of the same kind: the same vtable, as every trigger of a kind in the game has.</summary>
        internal Trigger(nint vtable)
        {
            Vtable = vtable;
            Address = _memory + 0x100;
            *(nint*)Address = vtable;
        }

        internal byte Answer { get => *(byte*)(Address + 0x20); set => *(byte*)(Address + 0x20) = value; }

        internal void Parts(params Trigger[] parts)
        {
            _parts = (nint)NativeMemory.AllocZeroed((nuint)(parts.Length * 8));
            for (var i = 0; i < parts.Length; i++) *(nint*)(_parts + i * 8) = parts[i].Address;
            *(nint*)(Address + 8) = _parts;
            *(int*)(Address + 0x14) = parts.Length;
        }

        public void Dispose()
        {
            NativeMemory.Free((void*)_memory);
            if (_parts != 0) NativeMemory.Free((void*)_parts);
        }
    }

    private static Trigger Leaf(byte answer, nint? evaluation = null) => new(Never, evaluation ?? Answer, AnyScope, 0) { Answer = answer };

    private static Trigger Block(JitLayout game, byte kind, params Trigger[] parts)
    {
        var block = new Trigger(Never, game.Evaluation, AnyScope, kind == 0 ? game.And : kind == 1 ? game.Nor : game.Or);
        block.Parts(parts);
        return block;
    }

    private static byte Run(JitLayout game, Trigger root, byte mode)
    {
        var code = TriggerJit.GenerateFor(game, root.Address, mode);
        Assert.NotEqual(0, code);
        Assert.True(JitCode.IsExecuteRead(code));
        return ((delegate* unmanaged<nint, nint, byte>)code)(root.Address, 0);
    }

    private static JitLayout Layout(nint evaluation) => new()
    {
        Evaluation = evaluation, AlwaysFalse = Never, And = Stub(0xC3), Nor = Stub(0xC3), Or = Stub(0xC3), Scripted = Stub(0xC3),
    };

    private static nint Counter() => (nint)NativeMemory.AllocZeroed(8);

    [Fact]
    public void TheThreeKindsAnswerAsTheGamesLoopDoes()
    {
        var counter = Counter();
        var game = Layout(Counting(counter));
        for (byte mode = 0; mode < 3; mode++)
        {
            using var a = Leaf(0);
            using var b = Leaf(0);
            using var root = Block(game, mode, a, b);
            var code = (delegate* unmanaged<nint, nint, byte>)TriggerJit.GenerateFor(game, root.Address, mode);
            Assert.NotEqual(0, (nint)code);
            foreach (var (x, y) in new[] { (0, 0), (0, 1), (1, 0), (1, 1) })
            {
                (a.Answer, b.Answer) = ((byte)x, (byte)y);
                var expected = mode == 0 ? x == 1 && y == 1 : mode == 1 ? x == 0 && y == 0 : x == 1 || y == 1;
                Assert.Equal(expected ? (byte)1 : (byte)0, code(root.Address, 0));
            }
        }
        NativeMemory.Free((void*)counter);
    }

    [Fact]
    public void ANestedBlockIsUnrolledUnlessTheGameMarksIt()
    {
        var asked = Counter();
        var or = Counting(asked);
        var counter = Counter();
        var game = Layout(Counting(counter));
        game.Or = or;
        using var yes = Leaf(1, game.Evaluation);
        using var inner = Block(game, 2, yes, yes);
        inner.Answer = 1;
        using var root = Block(game, 0, yes, inner);
        Assert.Equal(1, Run(game, root, 0));
        Assert.Equal(0UL, *(ulong*)asked);                   // opened: its parts were asked
        Assert.Equal(2UL, *(ulong*)counter);                 // the leaf before it, and the block's first: an or stops at a yes
        *(uint*)(inner.Address + 0x24) = 0x800;              // the game's mark on it: asked as a whole
        Assert.Equal(1, Run(game, root, 0));
        Assert.Equal(1UL, *(ulong*)asked);
        Assert.Equal(3UL, *(ulong*)counter);                 // the block's own evaluation, not its parts
        NativeMemory.Free((void*)asked);
        NativeMemory.Free((void*)counter);
    }

    [Fact]
    public void AScriptedTriggerIsItsInnerTrigger()
    {
        var counter = Counter();
        var game = Layout(Counting(counter));
        using var inner = Leaf(1);
        using var expectingYes = new Trigger(Never, game.Evaluation, AnyScope, game.Scripted);
        using var expectingNo = new Trigger(Never, game.Evaluation, AnyScope, game.Scripted);
        *(nint*)(expectingYes.Address + 0x60) = inner.Address;
        *(byte*)(expectingYes.Address + 0x58) = 1;
        *(nint*)(expectingNo.Address + 0x60) = inner.Address;
        *(byte*)(expectingNo.Address + 0x58) = 0;
        using var root = Block(game, 0, expectingYes, expectingNo);
        Assert.Equal(0, Run(game, root, 0));                 // the inner holds, and is asked to fail
        inner.Answer = 0;
        Assert.Equal(0, Run(game, root, 0));                 // the inner fails, and is asked to hold
        inner.Answer = 1;
        *(byte*)(expectingNo.Address + 0x58) = 1;
        Assert.Equal(1, Run(game, root, 0));                 // asked to hold both times
        NativeMemory.Free((void*)counter);
    }

    [Fact]
    public void APartThatMayNotEndTheBlockIsSkippedWhenItFails()
    {
        var counter = Counter();
        var game = Layout(Counting(counter));
        using var failing = new Trigger(Stub(0xB0, 0x01, 0xC3), Answer, AnyScope, 0) { Answer = 0 }; // may: always
        using var yes = Leaf(1);
        using var root = Block(game, 0, failing, yes);
        Assert.Equal(1, Run(game, root, 0));
        *(nint*)(failing.Vtable + 0x10) = Never;             // may: never: its failure ends the block
        Assert.Equal(0, Run(game, root, 0));
        NativeMemory.Free((void*)counter);
    }

    [Fact]
    public void AnEmptyBlockHoldsUnlessItIsAnOr()
    {
        var counter = Counter();
        var game = Layout(Counting(counter));
        using var empty = new Trigger(Never, game.Evaluation, AnyScope, 0);
        Assert.Equal(1, Run(game, empty, 0));
        Assert.Equal(1, Run(game, empty, 1));
        Assert.Equal(0, Run(game, empty, 2));
        NativeMemory.Free((void*)counter);
    }

    [Fact]
    public void AReadOnlyLeafAskedTwiceIsAskedOnce()
    {
        var counter = Counter();
        var game = Layout(Counting(counter));
        var stateSlot = Counter();
        game.GameState = stateSlot;                          // no game state behind the slot: the leaf is handed to its own evaluation
        game.TagToIndex = 0x10;
        game.Countries = 0x10;
        game.IsMajor = Stub(0xC3);
        using var first = new Trigger(Never, game.Evaluation, AnyScope, game.IsMajor) { Answer = 1 };
        using var second = new Trigger(first.Vtable) { Answer = 1 };
        *(byte*)(first.Address + 0x58) = 5;
        *(byte*)(second.Address + 0x58) = 5;
        using var root = Block(game, 0, first, second);
        Assert.Equal(1, Run(game, root, 0));
        Assert.Equal(1UL, *(ulong*)counter);
        *(byte*)(second.Address + 0x58) = 6;                 // another question: both are asked
        Assert.Equal(1, Run(game, root, 0));
        Assert.Equal(3UL, *(ulong*)counter);
        NativeMemory.Free((void*)counter);
        NativeMemory.Free((void*)stateSlot);
    }

    // ---- the table the compiled triggers live in ----

    [Fact]
    public void ATriggerIsCompiledAfterTenMeetingsInARow()
    {
        var slots = (ulong*)NativeMemory.AllocZeroed(16);
        var trigger = unchecked((nint)0x1234_5678_9ABCL);
        for (var i = 1; i < 10; i++) Assert.Equal(i, TriggerJit.Met(slots, trigger, 10));
        Assert.Equal(10, TriggerJit.Met(slots, trigger, 10));
        Assert.Equal(1, TriggerJit.Met(slots, trigger, 10));       // counted anew
        Assert.Equal(1, TriggerJit.Met(slots, trigger + 0x1000, 10)); // another trigger: the second slot
        Assert.Equal(2, TriggerJit.Met(slots, trigger + 0x1000, 10));
        Assert.Equal(1, TriggerJit.Met(slots, trigger + 0x2000, 10)); // a third: the colder slot starts over
        Assert.Equal(2, TriggerJit.Met(slots, trigger + 0x2000, 10));
        Assert.Equal(0, TriggerJit.Met(slots, trigger + 0x3000, 10)); // a fourth: a slot counted twice gives way
        Assert.InRange(TriggerJit.Set(trigger, 2), 0, 16383);
        NativeMemory.Free(slots);
    }

    [Fact]
    public void PartsAreToldApartByTheirAddressKindAndFirstBytes()
    {
        using var a = Leaf(0);
        using var b = Leaf(0);
        var parts = (nint*)NativeMemory.AllocZeroed(16);
        parts[0] = a.Address;
        parts[1] = b.Address;
        Assert.True(TriggerJit.Print((nint)parts, 2, out var print));
        Assert.NotEqual(0UL, print);
        a.Answer = 0;                                            // beyond its first 16 bytes: no change
        TriggerJit.Print((nint)parts, 2, out var again);
        Assert.Equal(print, again);
        *(byte*)(a.Address + 0xF) = 1;                           // within them: another print
        TriggerJit.Print((nint)parts, 2, out var changed);
        Assert.NotEqual(print, changed);
        Assert.False(TriggerJit.Print((nint)parts, 0, out _));
        Assert.False(TriggerJit.Print((nint)parts, 65, out _));
        nint* built = stackalloc nint[4];                        // a part built on the stack is refused
        built[0] = (nint)(built + 1);
        Assert.False(TriggerJit.Print((nint)built, 1, out _));
        NativeMemory.Free(parts);
    }
}
