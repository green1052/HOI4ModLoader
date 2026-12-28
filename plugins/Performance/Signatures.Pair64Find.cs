using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the pair-keyed Robin-Hood map's find (Pair64Find) ----

    /// <summary>
    /// RobinHoodMap24::Find(map, key{u32, u32}) -> the value's place or null: the two words hashed (the first above the
    /// second) by 0x49631A45, the walk in steps of 0x18 while the probe length at +4 lasts, the key at +8; the value is
    /// the bucket's +0x10, and a bucket that is the end of the range (the mask and the most probes, +0x14 and +0x18)
    /// gives null. Its twin, the erase, differs only after the walk: the match is the whole function.
    /// </summary>
    [Signature] public const string Pair64Find =
        "48 89 5C 24 08 48 8B 59 08 4C 8B D1 4C 63 59 14 44 8B 02 44 8B 4A 04 41 8B C0 48 C1 E0 20 49 03 C1 48 69 D0 45 1A 63 49 48 8B C2 48 C1 E8 20 48 63 C8 48 63 C2 48 33 C8 49 23 CB 48 8D 04 49 B1 01 38 4C C3 04 48 8D 04 C3 72 1C 0F 1F 44 00 00 44 3B 48 0C 75 06 44 3B 40 08 74 1F 48 83 C0 18 FE C1 3A 48 04 76 E9 41 0F B6 42 18 FF C0 41 03 C3 48 98 48 8D 0C 40 48 8D 04 CB 41 0F B6 52 18 45 33 C0 FF C2 41 03 D3 48 63 CA 48 8D 14 49 48 8D 0C D3 48 8B 5C 24 08 48 3B C1 48 8D 50 10 49 0F 44 D0 48 8B C2 C3";
}
