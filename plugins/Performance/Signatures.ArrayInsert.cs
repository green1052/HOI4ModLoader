using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the arrays' insert (ArrayInsert): CPdxArray of 8-byte pairs, insert at an index ----

    /// <summary>
    /// CPdxArray&lt;Pair8&gt;::InsertAt(array, index, value) -> where the pair was put: the data pointer at +0,
    /// the capacity at +8 and the size at +0xC; with room the pair goes at the index and the ones from there
    /// swap along; without room the array grows first (the jump). Five functions share this beginning; the
    /// ones whose far part swaps 8-byte pairs are told apart in code.
    /// </summary>
    [Signature(5)] public const string Pair8Insert =
        "48 89 5C 24 18 55 41 56 41 57 48 83 EC 20 48 63 41 0C 4C 8B F1 8B 49 08 49 8B D8 48 63 EA 3B C1 0F 85 ?? ?? ?? ?? FF C0 66 0F 6E C1 49 8B 4E 10 41 B8 04 00 00 00";
}
