using HOI4ModLoader;

namespace Performance;

/// <summary>
/// The third camera's frustum test of a province's four corners against a plane (four points at rdx, 16 bytes
/// apart: x, y, z and a fourth float) picks the plane's components by the signs of x, y and z one at a time, four
/// times over, with a scalar dot product each. Here the same sum is made for all three components at once, the
/// choice per component by a mask, in assembly over the loop's first instruction: a corner above the plane goes to
/// the game's cull path, otherwise the next corner; after the fourth, the game's pass path. The registers (rax) and
/// the xmm scratch are set again before the game reads them.
/// </summary>
internal static unsafe class WorkerFrustum
{
    private const int Length = 5, CullAt = 0x85, LoopAt = 0x92;

    internal static void Install(Logger log)
    {
        Part.Try(log, "the third camera's frustum loop", () =>
        {
            var site = Sig.Find(Signatures.WorkerFrustum);
            Patches.Asm(site, Length, Code(Cull(site), Pass(site)));
        });
    }

    /// <summary>Where the loop's <c>ja</c> at +0x85 goes: the corner is culled.</summary>
    internal static nint Cull(nint site)
    {
        var jump = (byte*)site + CullAt;
        if (jump[0] != 0x0F || jump[1] != 0x87) throw new InvalidOperationException("the frustum loop's cull jump is not where it was expected");
        return (nint)(jump + 6 + *(int*)(jump + 2));
    }

    /// <summary>Where the loop's <c>cmp r9,4; jl</c> at +0x92 ends: all four corners inside the plane.</summary>
    internal static nint Pass(nint site)
    {
        var loop = (byte*)site + LoopAt;
        if (loop[0] != 0x49 || loop[1] != 0x83 || loop[2] != 0xF9 || loop[3] != 0x04 || loop[4] != 0x0F || loop[5] != 0x8C)
            throw new InvalidOperationException("the frustum loop's back jump is not where it was expected");
        return (nint)(loop + 10);
    }

    /// <summary>
    /// The plane's two triples at rcx (the components for a positive and for a negative x, y and z) as two vectors,
    /// then per corner (xmm2 = x, y, z, w at rdx-8): the components by the signs (0 &lt; x, y, z), the products, their
    /// sum of three plus w, compared with xmm6 (0): above goes to <paramref name="cull"/>; else rdx on by 16, r9 on
    /// by one, and back while r9 is below 4, then <paramref name="pass"/>.
    /// </summary>
    internal static string[] Code(nint cull, nint pass) =>
    [
        "use64",
        "movups xmm0, [rcx]",
        "movsd xmm1, [rcx+0Ch]",
        "movss xmm3, [rcx+14h]",
        "movlhps xmm1, xmm3",
        "again:",
        "movups xmm2, [rdx-8]",
        "xorps xmm3, xmm3",
        "cmpltps xmm3, xmm2",
        "movaps xmm4, xmm0",
        "andps xmm4, xmm3",
        "andnps xmm3, xmm1",
        "orps xmm4, xmm3",
        "mulps xmm4, xmm2",
        "movaps xmm3, xmm4",
        "shufps xmm3, xmm3, 55h",
        "addss xmm4, xmm3",
        "movhlps xmm3, xmm4",
        "addss xmm4, xmm3",
        "shufps xmm2, xmm2, 0FFh",
        "addss xmm4, xmm2",
        "comiss xmm4, xmm6",
        "jbe @f",
        $"mov rax, 0x{(ulong)cull:X}",
        "jmp rax",
        "@@:",
        "add rdx, 10h",
        "inc r9",
        "cmp r9, 4",
        "jl again",
        $"mov rax, 0x{(ulong)pass:X}",
        "jmp rax",
    ];
}
