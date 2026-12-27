using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the accumulation of a unit's statistics (StatAccumulation) ----

    /// <summary>
    /// The accumulation of a unit's shares into a division's statistics: (dst, mod, src, scale a, scale b, take max,
    /// skip the 3rd, allow the 3E, divisor count); the statistics are those at +0x60 of dst and mod, the loop counts
    /// to 79 (cmp ebx, 4Fh at +0x1DD).
    /// </summary>
    [Signature] public const string StatAccumulation =
        "48 89 5C 24 08 48 89 6C 24 18 48 89 74 24 20 48 89 54 24 10 57 41 54 41 55 41 56 41 57 48 83 EC 10 4C 63 A4 24 80 00 00 00";
}
