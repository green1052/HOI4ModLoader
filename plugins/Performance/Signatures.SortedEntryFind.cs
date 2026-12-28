using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the sorted entries' find (SortedEntryFind) ----

    /// <summary>
    /// FindSortedEntry12(array, needle) -> the entry or the end: a binary search by the 8 bytes at +4 of each 12-byte
    /// entry (the data at +0, the count at +0xC) halving the byte length (the magic of 12 in mov rax), then the lower
    /// bound compared once more (the entry whenever its key is not below the wanted one). The match is the function's first bytes.
    /// </summary>
    [Signature] public const string SortedEntryFind =
        "48 89 74 24 10 57 48 63 41 0C 48 8B F2 4C 8B 09 4C 8D 04 40 48 B8 AB AA AA AA AA AA AA 2A 4E 8D 04 85 00 00 00 00 49 F7 E8";
}
