using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the overlords' chains (OverlordChain): who up a chain is at war with, or allied to, the other side's chain ----

    /// <summary>
    /// The two functions that walk a country's chain of overlords against another country's (output, country, the
    /// other's tag): the same head; the one that calls the war test at +0x141 is the war one, the one that zeroes a
    /// flag and sets another (+0x13A) before its call at +0x147 is the alliance one.
    /// </summary>
    [Signature(2)] public const string OverlordChain =
        "48 89 5C 24 10 48 89 74 24 18 55 57 41 54 41 56 41 57 48 8B EC 48 81 EC 80 00 00 00 0F 29 74 24 70 49 8B D8 4C 8B F2 4C 8B F9 48 8D 4D B0";

    /// <summary>
    /// CCountry::IsAtWarWith(country, a tag with its index) -> whether the country is at war with the tag's country:
    /// not with its own tag or index; else through its diplomacy's relations (+8) to the war (+0x2E8), which must
    /// have begun (+0x49 clear).
    /// </summary>
    [Signature] public const string AtWar =
        "48 8B 86 88 0F 00 00 48 63 57 04 48 8B 48 08 48 8B 04 D1 48 85 C0 74 24 48 8B 80 E8 02 00 00 48 85 C0 74 18 80 78 49 00 75 12 B0 01";
}
