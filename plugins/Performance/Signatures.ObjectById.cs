using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the lookups of an object by its id (ObjectById): three functions of one shape ----

    /// <summary>
    /// FindObjectById(array, id) -> the object: a debug check that the array (size at +0xC) has things in it, then a
    /// walk from the second place (the data at +0) for the object whose word at +8 is the id, the first object when
    /// there is none. Matched three times; the match is each function's first bytes.
    /// </summary>
    [Signature(3)] public const string ObjectById =
        "48 89 5C 24 10 57 48 83 EC 30 80 3D ?? ?? ?? ?? 00 8B DA 48 8B F9 74 54 80 3D ?? ?? ?? ?? 00 75 4B 83 79 0C 00 7F 45 48 8D 05 ?? ?? ?? ?? C6 44 24 40 00 48 89 44 24 28 48 8D 15 ?? ?? ?? ?? 48 8D 44 24 40 41 B1 01 41 B8 78 00 00 00 48 89 44 24 20 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 80 7C 24 40 00 88 05 ?? ?? ?? ?? 74 01 CC 48 63 47 0C 41 B8 01 00 00 00 41 3B C0 7E 24 4C 8B 17 4C 8B C8 41 8B C8 49 8D 52 08 48 8B 02 39 58 08 74 20";
}
