using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the 160-byte Robin-Hood map's emplace (Rh160Emplace) ----

    /// <summary>
    /// RobinHoodMap160::TryEmplace(map, out {bucket, inserted}, hash, key) -> out: the bucket at the hash's place of the
    /// mask (+0x14), walked in steps of 0xA0 while its probe length (+4) lasts, the 16-bit key compared with the bucket's
    /// +8; then the load check (size +1 over the mask against +0x1C) and the insert. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string Rh160Emplace =
        "48 89 5C 24 10 48 89 74 24 18 55 57 41 54 41 56 41 57 48 8D 6C 24 C9 48 81 EC D0 00 00 00 48 8B F1 4D 63 E0 48 63 49 14 41 B6 01 4C 8B D1 4D 8B F9 4D 23 D4 48 8B FA 4B 8D 1C 92 48 C1 E3 05 48 03 5E 08 44 38 73 04 72 1C 41 0F B7 01 0F 1F 00 3B 43 08 74 65";
}
