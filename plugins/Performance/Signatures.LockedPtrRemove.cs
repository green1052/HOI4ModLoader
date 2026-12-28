using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the locked pointer removal (LockedPtrRemove) ----

    /// <summary>
    /// RemoveLocked(array, pointer) -> whether anything went out: a lock taken (a byte told), the array (the data at +0,
    /// the size at +0xC) walked from the first place holding the pointer with every occurrence swapped out for the last
    /// one still in, then the unlock of a mutex when the lock was taken. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string LockedPtrRemove =
        "48 89 5C 24 10 57 48 83 EC 20 48 8B DA 48 8B F9 48 8D 4C 24 30 E8 ?? ?? ?? ?? 48 8B 07 4C 63 47 0C 4E 8D 0C C0 49 3B C1 74 20";
}
