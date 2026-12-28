using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the fixed-point square root's wrapper (FixedSqrtWrap) ----

    /// <summary>
    /// CFixedPoint::Sqrt's wrapper (in, out) -> out: the input compared with 10000 (cmp rdx,2710h), then a
    /// hundred times it (imul rax,rdx,64h) and a call to the plain root (0x257FEE0); above, the limit
    /// 3000000000 (mov r9d,0B2D05E00h) with a scaling by a thousandth.
    /// </summary>
    [Signature] public const string FixedSqrtWrap = "40 57 48 83 EC 20 48 8B FA 48 8B 11 48 81 FA 10 27 00 00 7F 46 48 6B C2 64";
}
