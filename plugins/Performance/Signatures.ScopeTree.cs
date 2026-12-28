using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the scope tree's soft clear (ScopeTreeClear) ----

    /// <summary>
    /// CScopeManager's clear of a scope tree (self, hard delete) -> void: the hard way frees the pool (+0x30) and the
    /// children (+0x18) through the array's destructor; the soft way (the jump over it at +0xD) recurses into each
    /// child with children (+0x34) at +0x10, zeroes the child's +0x1C and appends the children to the pool. The match
    /// is the function's first bytes.
    /// </summary>
    [Signature] public const string ScopeTreeClear =
        "40 53 56 57 48 83 EC 20 48 8B F9 84 D2 74 5E 65 48 8B 04 25 58 00 00 00 8B 15 ?? ?? ?? ?? B9 EC 20 00 00 48 8B 1C D0 48 03 D9 8B 03 39 05 ?? ?? ?? ?? 0F 8F ?? ?? ?? ?? 48 8D 15 ?? ?? ?? ?? 48 8D 4F 30 E8";
}
