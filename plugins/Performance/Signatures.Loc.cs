using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the localisation's lookup by hash (LocHashMemo) ----

    /// <summary>
    /// CLocalisation::FindByHash(self, hash) -> const char*: null for a count of 0 at +0x2C; else the first entry of
    /// the table at +0x20 (16 bytes each: the hash, the offset) not below the hash, by halvings, and the offset of
    /// that entry into the language's buffer when its hash is the one asked for.
    /// </summary>
    [Signature] public const string LocFindByHash =
        "48 63 41 2C 4C 8B D2 85 C0 75 03 33 C0 C3 4C 8B 41 20 4C 8B D8 49 C1 E3 04 4D 03 D8 48 85 C0 7E 40";
}
