using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the fixed-point square root (SqrtMemo) ----

    /// <summary>
    /// CFixedPoint::Sqrt(in, out) -> out: 0 for an input of 1 or less (cmp r11,1 at +8), else the game's step-by-step
    /// approximation, in fixed point of 100000.
    /// </summary>
    [Signature] public const string FixedSqrt =
        "40 53 4C 8B 19 48 8B DA 49 83 FB 01 7F 0C 48 C7 02 00 00 00 00 48 8B C2 5B C3";
}
