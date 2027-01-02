using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the quadtree's empty nodes (QuadtreeEmpty) ----

    /// <summary>
    /// The entity quadtree's update (node index, depth, tree, visible, system, time step, camera, render mask) -> void:
    /// the node's visibility from the camera's four planes at +0x1B8, then the entities of a node that has any, and
    /// the four children of every node called the same way while there is a depth left.
    /// </summary>
    [Signature] public const string QuadtreeUpdate = "48 8B C4 4C 89 40 18 89 50 10 89 48 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D A8";
}
