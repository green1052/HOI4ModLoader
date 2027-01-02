using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the variable map's write side (VarMap): TryEmplace and InsertOrGet, by their first instructions ----

    /// <summary>
    /// The variable map's TryEmplace(map, out result, hash, key, fallback) -> result (the bucket, then whether it was
    /// inserted): from the hash's place over 48-byte buckets while the probe lengths hold, the name's length then its
    /// bytes compared; a miss is inserted there, or after the map grew. The first bytes up to the key's copy tell it
    /// apart from the template's other sizes.
    /// </summary>
    [Signature] public const string VarMapTryEmplace =
        "48 89 5C 24 10 44 89 44 24 18 55 56 57 41 54 41 55 41 56 41 57 48 8B EC 48 83 EC 70 48 8B F9 49 63 C0 48 63 49 14 40 B6 01 4C 8B D1 4D 8B E9 4C 23 D0 4C 8B F2 4B 8D 1C 52 48 C1 E3 04 48 03 5F 08 40 38 73 04 72 5D 41 0F 10 01 0F 29 45 C0";

    /// <summary>
    /// CVariableMap::InsertOrGet(variable map, key, fallback) -> the place of the variable's value: the map at +0x10,
    /// the key hashed with FNV-1a from the basis, then TryEmplace; the value is at the bucket's +0x28. The basis loaded
    /// into r8d, after the map's offset, and the +0x28 after the call tell it apart from its twin that writes the fallback.
    /// </summary>
    [Signature] public const string VarMapInsertOrGet =
        "4C 89 44 24 18 48 83 EC 48 8B 42 08 48 83 C1 10 4C 8B 0A 4C 8B DA 41 B8 C5 9D 1C 81 85 C0 7E 1B 44 8B D0 41 0F B6 11 4D 8D 49 01 41 33 D0 44 69 C2 93 01 00 01 49 83 EA 01 75 E8 48 8D 44 24 60 4D 8B CB 48 8D 54 24 30 48 89 44 24 20 E8 ?? ?? ?? ?? 48 8B 44 24 30 48 83 C0 28";
}
