using HOI4ModLoader;

namespace Performance;

/// <summary>
/// At the start of the map's border graph, every pair of border midpoints is looked up in a table of known pairs
/// before its distance is compared with the closest pair so far, and the lookup (a string made, then a hash walk) is
/// the dear part for pairs that are too far anyway. Here the distance check (the one the loop makes 0xC7 bytes
/// later: dx² + dy² against r14d) is made first, in assembly, and a pair that is not closer goes on to the next one;
/// a pair that is closer runs the game's own lookup. The scratch registers (ecx, edx) are set again before the game
/// reads them.
/// </summary>
internal static unsafe class PairPreFilter
{
    private const int Length = 7, Check = 0xC7;

    internal static void Install(Logger log)
    {
        Part.Try(log, "the start-up pair loop's distance check", () =>
        {
            var site = Sig.Find(Signatures.PairPreFilter);
            Patches.Asm(site, Length, Code(Next(site)));
        });
    }

    /// <summary>Where the loop's own <c>cmp ebx,r14d; jge</c> at +0xC7 goes: the next pair.</summary>
    internal static nint Next(nint site)
    {
        var check = (byte*)site + Check;
        if (check[0] != 0x41 || check[1] != 0x3B || check[2] != 0xDE || check[3] != 0x0F || check[4] != 0x8D)
            throw new InvalidOperationException("the pair loop's distance check is not where it was expected");
        return (nint)(check + 9 + *(int*)(check + 5));
    }

    /// <summary>
    /// The seven bytes at the loop's top (mov [rbp-60h],eax; mov [rbp-5Ch],r13d) are replaced by the distance check,
    /// then the next pair when the pair is not closer (rax is set again before the game reads it), else the seven bytes.
    /// </summary>
    internal static string[] Code(nint next) =>
    [
        "use64",
        "mov ecx, [rsi]",
        "sub ecx, [rdi+4]",
        "mov edx, [rsi-4]",
        "sub edx, [rdi]",
        "imul ecx, ecx",
        "imul edx, edx",
        "add ecx, edx",
        "cmp ecx, r14d",
        "jl @f",
        $"mov rax, 0x{(ulong)next:X}",
        "jmp rax",
        "@@:",
        "mov [rbp-60h], eax",
        "mov [rbp-5Ch], r13d",
    ];
}
