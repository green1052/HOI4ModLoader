using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the two assembly stubs (PairPreFilter, WorkerFrustum) ----

    /// <summary>
    /// The top of the start-up border pair loop (mov [rbp-60h],eax; mov [rbp-5Ch],r13d, then the key built for the
    /// known-pair lookup): its first seven bytes are replaced by the distance check the loop makes 0xC7 bytes later
    /// (cmp ebx,r14d; jge to the next pair).
    /// </summary>
    [Signature] public const string PairPreFilter =
        "89 45 A0 44 89 6D A4 48 C7 44 24 50 00 00 00 00 C7 44 24 58 08 00 00 00";

    /// <summary>
    /// The third camera's frustum loop over a province's four corners (movss xmm4,[rdx-8] at the top; the scalar
    /// choice of the plane's components by the signs of x, y and z; comiss with xmm6 and a ja to the cull path at
    /// +0x85; inc r9, add rdx,10h, cmp r9,4, jl back at +0x92): its first five bytes are replaced by the vector loop.
    /// </summary>
    [Signature] public const string WorkerFrustum =
        "F3 0F 10 62 F8 F3 0F 10 52 FC F3 0F 10 0A 0F 2F E6";
}
