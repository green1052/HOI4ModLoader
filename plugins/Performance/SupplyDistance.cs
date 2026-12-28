using HOI4ModLoader;

namespace Performance;

/// <summary>
/// A supply node's share of its distance in the loop over a province's (node, country) pairs (24 bytes each, the
/// divisor in r14): for every pair but the last the game divides the node's distance (at +8) times 100000 by the
/// divisor with a division instruction, and the last pair's share is not used (the loop goes on with r15 = rdi).
/// Here the last pair is recognised before the division (its address plus 0x18 is the list's end, kept on the
/// stack), and the others divide without the instruction when both operands fit in 32 bits or the divisor is 1; the
/// rest is the game's own division. The same value comes out of it.
/// </summary>
internal sealed unsafe class SupplyDistance
{
    // jne +5; mov r15,rdi; jmp: the non-last pair goes on with the quotient, the last one over its use.
    private const string Branch = "75 05 4C 8B FF EB";

    internal void Install(Logger log) => Part.Try(log, "the supply distance's division", Install);

    private static void Install()
    {
        var site = Sig.Find(Signatures.SupplyDistanceDivision);
        ReadOnlySpan<byte> branch = Convert.FromHexString(Branch.Replace(" ", ""));
        if (!new ReadOnlySpan<byte>((byte*)site + 0x44, branch.Length).SequenceEqual(branch)) throw new InvalidOperationException("the supply distance's loop does not branch as expected at +0x44");
        var nonlast = site + 0x4B;
        var last = nonlast + *(sbyte*)(site + 0x4A);
        _ = Patches.Asm(site, 14, "use64",
            "lea rax, [r11+18h]", "cmp rax, [rsp+68h]", "jne not_last",
            "mov r15, rdi", $"mov rax, 0x{last:X}", "jmp rax",
            "not_last:",
            "mov rcx, [r11+8]", "mov rax, 7FFFFFFFFFFFFFFEh", "add rax, rcx", "cmp rax, -4", "ja is_sentinel",
            "test rcx, rcx", "jz done",
            "imul rax, rcx, 100000", "mov r8, rax", "or r8, r14", "shr r8, 32", "jnz chk_one",
            "xor edx, edx", "div r14d", "mov ecx, eax", "jmp done",
            "chk_one:",
            "test rax, rax", "js slow", "lea r8, [r14-1]", "test r8, r8", "jne slow",
            "bsf ecx, r14", "shr rax, cl", "mov rcx, rax", "jmp done",
            "slow:",
            "cqo", "idiv r14", "mov rcx, rax", "jmp done",
            "is_sentinel:",
            "mov ecx, 0xFFFFFFFF",
            "done:",
            $"mov rax, 0x{nonlast:X}", "jmp rax");
    }

    /// <summary>
    /// What the stub leaves in rcx for a pair: the sentinel for a distance the game's check rejects, 0 for the
    /// distance 0, a 32-bit division when the product and the divisor both fit in 32 bits, the product as it is
    /// for the divisor 1 and a product that is not negative, and the game's division else.
    /// </summary>
    internal static long Share(long distance, long divisor)
    {
        if (unchecked((ulong)distance + 0x7FFFFFFFFFFFFFFEUL) > 0xFFFFFFFFFFFFFFFCUL) return -1;
        if (distance == 0) return 0;
        var product = unchecked(distance * 100000);
        if (((ulong)product | (ulong)divisor) >> 32 == 0) return (uint)product / (uint)divisor;
        return product < 0 || divisor != 1 ? product / divisor : product;
    }

    /// <summary>The game's expression: the sentinel, else the distance times 100000 over the divisor, as its division instruction rounds.</summary>
    internal static long Game(long distance, long divisor) => unchecked((ulong)distance + 0x7FFFFFFFFFFFFFFEUL) > 0xFFFFFFFFFFFFFFFCUL ? -1 : unchecked(distance * 100000) / divisor;
}
