using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply node's motorization need (SupplyMotorSearch): the search over 40-byte records and the need itself ----

    /// <summary>
    /// The search over a list of 40-byte records keyed by two ints (list, key) -> the record or the list's end: the
    /// first record not less than the key, returned when it is the key.
    /// </summary>
    [Signature] public const string SupplyMotorSearch =
        "48 89 5C 24 10 48 89 6C 24 18 57 48 63 41 0C 48 8B FA 4C 8B 09 BD 01 00 00 00";

    /// <summary>
    /// A supply node's motorization need (node, its holder): the need at +0x130 is cleared, and the holder's tag
    /// (+0x78, the tag at +8) names the row of the supply system's array at +0x40 whose listed countries' nodes are
    /// gone through. The match is the function's first byte.
    /// </summary>
    [Signature] public const string SupplyMotorNeed =
        "48 8B C4 48 89 50 10 48 89 48 08 53 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 78 4C 8B 7A 78";
}
