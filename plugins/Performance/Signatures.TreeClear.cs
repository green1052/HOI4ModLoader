using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the tree's clear (TreeClear): std::_Tree's clear of 0x30-byte nodes ----

    /// <summary>
    /// std::_Tree::clear(tree) -> void: the head at +0 and the size at +8; the root (the head's parent) walked
    /// with a call on its right subtree, then operator delete with the node's size, then on to its left. The size
    /// 30h in mov edx,30h picks the tree of 16-byte values out of its two siblings (28h and 20h).
    /// </summary>
    [Signature] public const string Tree48Clear =
        "48 8B 39 48 8B F1 48 8B 5F 08 80 7B 19 00 75 26 90 4C 8B 43 10 48 8B D6 48 8B CE E8 ?? ?? ?? ?? 48 8B CB BA 30 00 00 00 48 8B 1B E8";
}
