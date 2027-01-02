using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the 2D tree's transform update (TwoDTreeTransform) ----

    /// <summary>
    /// C2DTree::UpdateTransform(root, parent position, parent alpha) -> void: the widget's own place (+0x80) on the
    /// parent's, the alpha (+0x124) scaled, +0xC8 cleared and the three written, then the children (+0xD0, +0xDC) each
    /// through a recursive call. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string TwoDTreeTransform =
        "48 89 5C 24 18 57 48 83 EC 30 48 8B 81 80 00 00 00 48 89 44 24 40 48 8B 02 F3 0F 10 4C 24 40 F3 0F 10 44 24 44 48 89 44 24 48 F3 0F 58 4C 24 48 F3 0F 58 44 24 4C 0F 29 74 24 20 0F 28 F2 F3 0F 59 B1 24 01 00 00";
}
