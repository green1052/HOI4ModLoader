using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the case-insensitive Robin-Hood lookup (CiRobinHood) ----

    /// <summary>
    /// FindNoCase(table, out iterator, string view) -> out iterator: the view's bytes (the pointer at +0, the length
    /// at +8) hashed in FNV-1a (the basis in mov r11d) with the ASCII letters lowercased, then the walk in steps of
    /// 0x30 from the mask's place (+0x14) while the probe length at +4 lasts, a bucket of the view's length (+0x18)
    /// compared through a call. The match is the function's first bytes through the hash loop's head.
    /// </summary>
    [Signature] public const string CiRobinHood =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 50 41 8B 40 08 49 8B F0 4D 8B 08 4C 8B F2 48 8B E9 41 BB C5 9D 1C 81 85 C0 7E 39 44 8B D0 66 0F 1F 84 00 00 00 00 00 45 0F B6 01 4D 8D 49 01 41 8D 40 20 0F B6 C8 41 8D 50 BF 80 FA 19 41 0F 47 C8";
}
