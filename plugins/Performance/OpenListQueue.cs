using HOI4ModLoader;

namespace Performance;

/// <summary>
/// The pathfinder's open list is a ring whose two queue indices each move on by one with a signed remainder by the
/// capacity: a division each time, and a second one for a negative index. An index is always below the capacity,
/// so it wraps only there: at five places the division gives way to that (one more, and zero when the capacity is
/// reached). A place is written only while the game's bytes there are the expected ones.
/// </summary>
internal sealed unsafe class OpenListQueue
{
    // The index in r14d, the capacity in r15d: lea eax,[r14+1]; test eax,eax; jns; neg eax; cdq; idiv r15d; mov r14d,r15d; sub r14d,edx; jmp; cdq; idiv r15d; mov r14d,edx.
    internal static readonly string R14Before = "41 8D 46 01 85 C0 79 0E F7 D8 99 41 F7 FF 45 8B F7 44 2B F2 EB 07 99 41 F7 FF 44 8B F2";
    // xor eax,eax; inc r14d; cmp r14d,r15d; cmove r14d,eax; then seventeen no-ops.
    internal static readonly string R14After = "31 C0 41 FF C6 45 39 FE 44 0F 44 F0 90 90 90 90 90 90 90 90 90 90 90 90 90 90 90 90 90";
    // The index in esi: the same with lea eax,[rsi+1], mov esi,r15d, sub esi,edx and mov esi,edx.
    internal static readonly string EsiBefore = "8D 46 01 85 C0 79 0D F7 D8 99 41 F7 FF 41 8B F7 2B F2 EB 06 99 41 F7 FF 8B F2";
    internal static readonly string EsiAfter = "31 C0 FF C6 44 39 FE 0F 44 F0 90 90 90 90 90 90 90 90 90 90 90 90 90 90 90 90";

    // The places, from the starts of the two patterns: the first pattern's function holds three, the second's two.
    // In both replacements the zeroing goes first, then the increment and the compare, so the conditional move sees the compare's flags: after the xor alone it would move every time.
    private static readonly (int Offset, bool R14)[] First = [(0x16, true), (0x3C, false), (0x95, false)], Second = [(0x15, true), (0x3B, false)];

    internal void Install(Logger log) => Part.Try(log, "the open list's queue wrap", Patch);

    private static void Patch()
    {
        var first = Sig.Find(Signatures.OpenListRing);
        var second = Sig.Find(Signatures.OpenListRingSecond);
        // Both patterns lie in the pathfinder's one function.
        var function = Sig.Function(first).Begin;
        if (function == 0 || Sig.Function(second).Begin != function) throw new InvalidOperationException("the open list's ring is not in one function");
        foreach (var (offset, r14) in First) Replace(first + offset, r14);
        foreach (var (offset, r14) in Second) Replace(second + offset, r14);
    }

    private static void Replace(nint at, bool r14) => Patches.Bytes(at, r14 ? R14Before : EsiBefore, r14 ? R14After : EsiAfter);
}
