using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the sparse set's remove all (SparseRemove): a set of tagged objects taken out of every container holding it ----

    /// <summary>
    /// CSparseIndexedSet::RemoveAll(set) -> void: the containers at +0x20 with their count at +0x2C; each one's
    /// array at +0xC8, size at +0xD4, index map at +0xE0 and capacity at +0xEC; the set's own index from its tag
    /// (the call when its first dword is not 0), and the array walked to swap every occurrence out.
    /// </summary>
    [Signature] public const string SparseRemoveAll =
        "40 53 55 41 57 48 83 EC 20 45 33 FF 48 8B D9 41 8B EF 44 39 79 2C 0F 8E ?? ?? ?? ?? 48 89 7C 24 48 4C 89 74 24 50 45 8B F7 48 89 74 24 40 66 90 48 8B 43 20 49 8B 3C 06 44 39 3B 75 05";
}
