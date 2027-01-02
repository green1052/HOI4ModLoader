using HOI4ModLoader;

namespace Performance;

/// <summary>
/// The exe's static CRT memcmp is the CRT's own: bytes until the first pointer is aligned to 8, then quadwords
/// byte-swapped for their order. Here the function's first 14 bytes give way to code that compares 16 bytes at a
/// time with SSE2 and finds the first differing byte from the mask; the first 16 bytes are compared before anything
/// else, a tail under 16 by two quadwords (the first and the last, byte-swapped), a tail under 8 by bytes. The
/// result is the CRT's own (-1, 0, 1) and nothing beyond the two ranges is read.
/// </summary>
internal static unsafe class CrtMemcmp
{
    /// <summary>sub rdx,rcx; cmp r8,8; jb; test cl,7; jz: whole instructions to the byte.</summary>
    private const int Length = 14;

    /// <summary>The function's first 14 bytes, then its compare's own end at +0xB8 (bswap, bswap, cmp, sbb, sbb, ret): the shape the patch needs.</summary>
    private static readonly byte[] Head = [0x48, 0x2B, 0xD1, 0x49, 0x83, 0xF8, 0x08, 0x72, 0x22, 0xF6, 0xC1, 0x07, 0x74, 0x14];
    private static readonly byte[] End = [0x48, 0x0F, 0xC8, 0x48, 0x0F, 0xC9, 0x48, 0x3B, 0xC1, 0x1B, 0xC0, 0x83, 0xD8, 0xFF, 0xC3];

    internal static void Install(Logger log) =>
        Part.Try(log, "the CRT's memcmp", () =>
        {
            var at = Sig.Find(Signatures.CrtMemcmp);
            if (!Shaped((byte*)at)) throw new InvalidOperationException("the memcmp is not as it was expected");
            Patches.Asm(at, Length, Code);
        });

    /// <summary>Whether the function at <paramref name="at"/> begins as the game's memcmp does and ends its compare the same way.</summary>
    internal static bool Shaped(byte* at) =>
        new ReadOnlySpan<byte>(at, Head.Length).SequenceEqual(Head) && new ReadOnlySpan<byte>(at + 0xB8, End.Length).SequenceEqual(End);

    /// <summary>The comparison in place of the function's first bytes, position-independent, in the volatile registers alone (a leaf).</summary>
    internal static readonly string[] Code =
    [
        "use64",
        "cmp r8, 16",
        "jb small",
        "movdqu xmm0, [rcx]",
        "movdqu xmm1, [rdx]",
        "pcmpeqb xmm0, xmm1",
        "pmovmskb eax, xmm0",
        "cmp eax, 0xFFFF",
        "jne diff",
        "add rcx, 16",
        "add rdx, 16",
        "sub r8, 16",
        "je zero",
        "step:",
        "cmp r8, 16",
        "jb tail",
        "movdqu xmm0, [rcx]",
        "movdqu xmm1, [rdx]",
        "pcmpeqb xmm0, xmm1",
        "pmovmskb eax, xmm0",
        "cmp eax, 0xFFFF",
        "jne diff",
        "add rcx, 16",
        "add rdx, 16",
        "sub r8, 16",
        "jne step",
        "zero:",
        "xor eax, eax",
        "ret",
        "tail:",
        "cmp r8, 8",
        "jb small",
        "mov rax, [rcx]",
        "mov r10, [rdx]",
        "bswap rax",
        "bswap r10",
        "cmp rax, r10",
        "jne order",
        "mov rax, [rcx+r8-8]",
        "mov r10, [rdx+r8-8]",
        "bswap rax",
        "bswap r10",
        "cmp rax, r10",
        "je zero",
        "order:",
        "sbb eax, eax",
        "sbb eax, -1",
        "ret",
        "small:",
        "test r8, r8",
        "je zero",
        "bytemore:",
        "movzx eax, byte [rcx]",
        "movzx r10d, byte [rdx]",
        "cmp eax, r10d",
        "ja above",
        "jb below",
        "inc rcx",
        "inc rdx",
        "dec r8",
        "jne bytemore",
        "jmp zero",
        "diff:",
        "not eax",
        "bsf eax, eax",
        "movzx r10d, byte [rcx+rax]",
        "movzx eax, byte [rdx+rax]",
        "cmp r10d, eax",
        "ja above",
        "below:",
        "mov eax, -1",
        "ret",
        "above:",
        "mov eax, 1",
        "ret",
    ];
}
