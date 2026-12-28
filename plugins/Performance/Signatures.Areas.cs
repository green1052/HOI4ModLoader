using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the theatre manager's areas (AreaRebuild) ----

    /// <summary>
    /// CArea::AddProvince(area, province): the province looked for in the area's list (the pointer at 0x20, the count at
    /// 0x2C), then registered with the area and pushed; the area marked changed (the byte at 0x7D). The match is the
    /// function's first bytes up to the found check.
    /// </summary>
    [Signature] public const string AreaAddProvince =
        "48 89 5C 24 08 48 89 54 24 10 57 48 83 EC 20 48 63 41 2C 45 33 C9 4C 8B D2 48 8B D9 85 C0 7E 2C 48 8B D0 45 8B C1 48 8B 41 20 66 0F 1F 44 00 00 4C 39 10 74 11 41 FF C1 49 FF C0 48 83 C0 08 4C 3B C2 7C EC EB 06 41 83 F9 FF 75 2D";

    /// <summary>
    /// The matching of new areas' entries (0xC0 bytes each, their first 16 the key) to the existing areas (their key the
    /// qword at 0x70): for each area its key looked for among the entries, else the key resolved another way. The match
    /// is the function's first bytes.
    /// </summary>
    [Signature] public const string AreaMatchEntries =
        "48 89 5C 24 18 48 89 54 24 10 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 40 4D 8B F8 4C 8B F1 48 8D 4C 24 30 E8 ?? ?? ?? ?? 90 49 63 76 0C";

    /// <summary>
    /// Whether an object's list of 16-byte pairs (the pointer at 0x48, the count at 0x54) and an array's (its first
    /// pointer, the count at 0x0C) share a pair. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string AreaCommonPairs =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 63 72 0C 4C 8B F2 85 F6 74 59 48 63 41 54 85 C0 7E 51 48 8B 79 48";
}
