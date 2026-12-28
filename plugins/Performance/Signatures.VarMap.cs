using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the variable map (VarMap): Find, HasVar and GetVar, by their first instructions ----

    /// <summary>
    /// CVariableMap::Find(map, out iterator, key) -> the iterator. Hashes the key's bytes with FNV-1a from its place in
    /// the map's 48-byte buckets, and walks while the buckets' probe lengths hold.
    /// </summary>
    [Signature] public const string VarMapFind = "48 89 5C 24 18 48 89 7C 24 20 41 54 41 56 41 57 48 83 EC 30 41 8B 40 08 4C 8B F2 4D 8B 08 4C 8B F9 41 BB C5 9D 1C 81";

    /// <summary>
    /// CVariableMap::HasVar(variable map, key) -> whether there is such a variable: Find on the map at +0x10, then
    /// whether the iterator's bucket is not the end's (probe length 0xFF).
    /// </summary>
    [Signature] public const string VarMapHasVar = "48 83 EC 28 4C 8B C2 48 83 C1 10 48 8D 54 24 30 E8 ?? ?? ?? ?? 48 8B 08 80 79 04 FF 0F 95 C0 48 83 C4 28 C3";

    /// <summary>
    /// CVariableMap::GetVar(variable map, out value, key, fallback) -> out. Find on the map at +0x10: the bucket's value
    /// at +0x28, or the fallback when the iterator is the end's.
    /// </summary>
    [Signature] public const string VarMapGetVar = "48 89 5C 24 10 4C 89 4C 24 20 57 48 83 EC 20 48 8D 59 10 48 8B FA 48 8B CB 48 8D 54 24 30";
}
