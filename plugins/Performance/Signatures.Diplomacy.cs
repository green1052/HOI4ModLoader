using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- diplomacy's three questions (Diplomacy): a special relation, access, and a war goal action ----

    /// <summary>
    /// CDiplomacy::HasSpecialRelation(diplomacy, tag, reason, check allies) -> whether the relation (an array of
    /// 12-byte entries at +0x3C0, its count at +0x3CC) holds one with the reason for the tag's country, else, when
    /// asked, for one of the allies' diplomacies (+0x3D8, their count at +0x3E4).
    /// </summary>
    [Signature] public const string DiplomacyHasSpecialRelation =
        "40 53 55 57 41 55 41 56 41 57 48 83 EC 28 8B 02 4C 8B FA 89 44 24 64 45 0F B6 E9 48 63 81 CC 03 00 00 45 8B F0";

    /// <summary>CDiplomacy::HasAccessTo(diplomacy, tag) -> whether access was given: nothing comes of an empty access list (its count at +0x74).</summary>
    [Signature] public const string DiplomacyHasAccessTo =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 8B D9 4C 8B F2 48 8B CA E8 ?? ?? ?? ?? 48 8B 7B 68 48 8B A8 88 0F 00 00 48 63 43 74 48 8D 34 C7 48 3B FE 74 43";

    /// <summary>
    /// Whether a country (its tag) has a war goal action on another (tag): the country's access manager (five lists in
    /// it) is asked first.
    /// </summary>
    [Signature] public const string DiplomacyHasWargoalAction =
        "48 89 5C 24 08 55 56 57 41 54 41 55 41 56 41 57 48 81 EC 90 01 00 00 4C 8B F2 48 8B E9 E8 ?? ?? ?? ?? 48 8B D8 48 89 84 24 E8 01 00 00 48 8D 4C 24 30";
}
