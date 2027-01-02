using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The supply system's reset for its next update: the sparse maps (0x1584050, a map's index map at +0, its entries
/// of 0xD8 bytes at +0x18) have every entry's province index marked missing, their entries cleared through the game's
/// clear, and two lists at +0x48 and +0x60 filled with -1 over the game state's two sizes (+0x2D4 and +0x2EC) through
/// the game's resize; the update's work (0x12B4850, the sparse map at +0x40) resets that map, clears the list at
/// +0xB8, zeroes its counters, clears the range at +0x2A8 through the game's clear, sweeps the flagged bytes of two
/// arrays (+0x28 by 12 bytes, +0x8 by 24) until their counts are down, and sets the rest. The game asks its debug
/// flags around every step; here the steps are the game's own functions called straight.
/// </summary>
internal sealed unsafe class SupplyReset
{
    [Function(CallingConventions.Microsoft)] private delegate void ResetFn(byte* self);

    // mov [rsp+70h],rdi; call rel32: the entries' clear.
    private static ReadOnlySpan<byte> ClearCall => [0x48, 0x89, 0x7C, 0x24, 0x70, 0xE8];
    // lea r8,[rsp+68h]; lea rcx,[rbx+48h]; mov edx,[rdx+disp32]: the first list's size, after mov rdx,[rip+disp32] took the game state.
    private static ReadOnlySpan<byte> FirstList => [0x4C, 0x8D, 0x44, 0x24, 0x68, 0x48, 0x8D, 0x4B, 0x48, 0x8B, 0x92];
    // The same for the list at +0x60.
    private static ReadOnlySpan<byte> SecondList => [0x4C, 0x8D, 0x44, 0x24, 0x68, 0x48, 0x8D, 0x4B, 0x60, 0x8B, 0x92];
    private static ReadOnlySpan<byte> StateRead => [0x48, 0x8B, 0x15];
    // lea rcx,[rbx+0B8h]; call rel32 and mov r8d,[rbx+2B4h]; call rel32: the work list's clear and the range's clear.
    private static ReadOnlySpan<byte> WorkClearCall => [0x48, 0x8D, 0x8B, 0xB8, 0x00, 0x00, 0x00, 0xE8];
    private static ReadOnlySpan<byte> RangeClearCall => [0x44, 0x8B, 0x83, 0xB4, 0x02, 0x00, 0x00, 0xE8];

    private static nint _state, _clear, _resize, _workClear, _rangeClear;
    private static int _first, _second;
    private IHook<ResetFn>? _sparse, _work;

    /// <summary>Installs the sparse maps' reset, and the work's with it.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the sparse maps' reset", () =>
        {
            var at = Sig.Find(Signatures.SupplyResetSparse);
            (_state, _clear, _resize, _first, _second) = SparseParts(at);
            _sparse = Patches.Hook<ResetFn>(at, Sparse);
        });
        if (_sparse == null) return;
        Part.Try(log, "the supply work's reset", () =>
        {
            var at = Sig.Function(Sig.Find(Signatures.SupplyResetWork)).Begin;
            (_workClear, _rangeClear) = WorkParts(at);
            _work = Patches.Hook<ResetFn>(at, Work);
        });
    }

    /// <summary>
    /// The game state's slot, the entries' clear, the list resize and the two sizes the reset at <paramref name="at"/>
    /// reads: each from the function's first 0x290 bytes, where each lies once.
    /// </summary>
    internal static (nint State, nint Clear, nint Resize, int First, int Second) SparseParts(nint at)
    {
        var code = new ReadOnlySpan<byte>((byte*)at, 0x290);
        static int Once(ReadOnlySpan<byte> code, ReadOnlySpan<byte> pattern)
        {
            var i = code.IndexOf(pattern);
            if (i < 0 || code[(i + 1)..].IndexOf(pattern) >= 0) throw new InvalidOperationException("the sparse maps' reset does not read its lists and call its clears as expected");
            return i;
        }
        var clear = Once(code, ClearCall);
        var first = Once(code, FirstList);
        var second = Once(code, SecondList);
        // Seven bytes before the first list's read: mov rdx,[rip+disp32] taking the game state.
        const int before = 7;
        if (!code[(first - before)..(first - before + StateRead.Length)].SequenceEqual(StateRead)) throw new InvalidOperationException("the sparse maps' reset does not read the game state before its first list");
        var state = at + first - before + StateRead.Length + 4 + MemoryMarshal.Read<int>(code[(first - before + StateRead.Length)..]);
        // Each list's size is the four bytes after its read, then the call's opcode: the resize's target is its four bytes of distance and where it ends.
        static nint Resize(nint at, ReadOnlySpan<byte> code, int list, int length) => at + list + length + 9 + MemoryMarshal.Read<int>(code[(list + length + 5)..]);
        var resize = Resize(at, code, first, FirstList.Length);
        if (Resize(at, code, second, SecondList.Length) != resize) throw new InvalidOperationException("the sparse maps' reset does not resize both lists through one function");
        return (state, at + clear + ClearCall.Length + 4 + MemoryMarshal.Read<int>(code[(clear + ClearCall.Length)..]), resize,
            MemoryMarshal.Read<int>(code[(first + FirstList.Length)..]), MemoryMarshal.Read<int>(code[(second + SecondList.Length)..]));
    }

    /// <summary>The work list's clear and the range's clear the work's reset at <paramref name="at"/> calls, each from its first 0x150 bytes where each lies once.</summary>
    internal static (nint WorkClear, nint RangeClear) WorkParts(nint at)
    {
        var code = new ReadOnlySpan<byte>((byte*)at, 0x150);
        static nint Target(nint at, ReadOnlySpan<byte> code, ReadOnlySpan<byte> pattern)
        {
            var i = code.IndexOf(pattern);
            if (i < 0 || code[(i + 1)..].IndexOf(pattern) >= 0) throw new InvalidOperationException("the supply work's reset does not call its clears as expected");
            return at + i + pattern.Length + 4 + MemoryMarshal.Read<int>(code[(i + pattern.Length)..]);
        }
        return (Target(at, code, WorkClearCall), Target(at, code, RangeClearCall));
    }

    private static void Sparse(byte* self)
    {
        var map = *(int**)self;
        var entries = *(byte**)(self + 0x18);
        var end = entries + *(int*)(self + 0x24) * 0xD8L;
        for (var entry = entries; entry != end; entry += 0xD8) map[*(ushort*)entry] = -1;
        ((delegate* unmanaged<byte*, void>)_clear)(self + 0x18);
        *(int*)(self + 0x3C) = 0;
        *(int*)(self + 0x54) = 0;
        var state = *(byte**)_state;
        var minus = -1;
        ((delegate* unmanaged<byte*, int, int*, void>)_resize)(self + 0x48, *(int*)(state + _first), &minus);
        *(int*)(self + 0x6C) = 0;
        ((delegate* unmanaged<byte*, int, int*, void>)_resize)(self + 0x60, *(int*)(state + _second), &minus);
        *(int*)(self + 0x3C) = 0;
    }

    private static void Work(byte* self)
    {
        Sparse(self + 0x40);
        ((delegate* unmanaged<byte*, void>)_workClear)(self + 0xB8);
        *(int*)(self + 0x2CC) = 0;
        *(int*)(self + 0x2E4) = 0;
        *(int*)(self + 0x2FC) = 0;
        *(int*)(self + 0x0DC) = 0;
        *(int*)(self + 0x10C) = 0;
        *(int*)(self + 0x1DC) = 0;
        *(int*)(self + 0x124) = 0;
        *(int*)(self + 0x0F4) = 0;
        *(int*)(self + 0x20C) = 0;
        *(int*)(self + 0x1F4) = 0;
        *(int*)(self + 0x29C) = 0;
        ((delegate* unmanaged<byte*, int, int, void>)_rangeClear)(self + 0x2A8, 0, *(int*)(self + 0x2B4));
        *(int*)(self + 0x2B4) = 0;
        *(int*)(self + 0x1A8) = -1;
        *(long*)(self + 0x1A0) = 0;
        *(int*)(self + 0x314) = 0;
        *(long*)(self + 0x130) = 0;
        *(long*)(self + 0x138) = 0;
        *(long*)(self + 0x1B0) = 0;
        Sweep(*(byte**)(self + 0x28), 12, (int*)(self + 0x30));
        *(int*)(self + 0x1AC) = 0;
        *(int*)(self + 0x140) = 0;
        *(int*)(self + 0x184) = 0;
        Sweep(*(byte**)(self + 8) + 4, 24, (int*)(self + 0x10));
        *(int*)(self + 0x180) = 0;
        *(int*)(self + 0x174) = 0;
        *(int*)(self + 0x194) = 0;
        *(int*)(self + 0x1C4) = 0;
        *(int*)(self + 0x224) = 0;
        *(long*)(self + 0x160) = 100000;
    }

    /// <summary>Clears the flagged bytes of an array of <paramref name="stride"/> bytes, each cleared one taking its count down, until the count is down.</summary>
    internal static void Sweep(byte* first, int stride, int* count)
    {
        while (*count > 0)
        {
            if (*first != 0)
            {
                *first = 0;
                --*count;
            }
            first += stride;
        }
    }
}
