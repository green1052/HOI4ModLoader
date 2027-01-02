using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the string hash map (StringHashMap) ----

    /// <summary>
    /// CPdxStringHashMap::Find(map, key) -> the entry or 0: hashes the key (the game's Hash61, each byte added and
    /// multiplied by 0x3D), takes the bucket by the remainder of the capacity (+4), and walks its chain comparing each
    /// entry's string (at +0x10) by length and bytes. The game has two clones of it (one with the string at +0x28, one
    /// that logs when nothing is found): the whole function tells this one.
    /// </summary>
    [Signature] public const string StringHashMapFind =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 8B D9 48 8B FA 48 8B CA E8 ?? ?? ?? ?? 33 D2 F7 73 04 48 8B 5B 08 48 8B 1C D3 48 85 DB 74 53 48 8B 6F 18 4C 8B 77 10 0F 1F 40 00 66 66 0F 1F 84 00 00 00 00 00 48 8B 33 48 8B D7 48 8D 4E 10 48 83 FD 0F 76 03 48 8B 17 48 83 79 18 0F 4C 8B 41 10 76 03 48 8B 09 4D 3B C6 75 0E 4D 85 C0 74 2F E8 ?? ?? ?? ?? 85 C0 74 26 48 8B 5B 08 48 85 DB 75 C3 33 C0 48 8B 5C 24 30 48 8B 6C 24 38 48 8B 74 24 40 48 8B 7C 24 48 48 83 C4 20 41 5E C3 48 8B C6 EB E0";
}
