using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the GUI tree's render (RenderTree) ----

    /// <summary>
    /// CGraphics::Render2dTree(graphics, initial place, root, initial clipping or null, out drawn, out under the
    /// mouse, out overlays, initial scale) -> void: the tree of 2D nodes walked a level at a time (a global queue of
    /// 0x30-byte entries), each node evaluated by its first call, a level of 12 or more new nodes through the
    /// parallel patterns library, and the three lists filled by its last call.
    /// </summary>
    [Signature] public const string Render2dTree =
        "48 89 5C 24 20 55 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 F9 48 81 EC 00 01 00 00 48 8B 81 78 01 00 00 49 8B F1 F2 0F 10 81 D8 01 00 00 4D 8B F0 48 89 45 57 48 8B FA";
}
