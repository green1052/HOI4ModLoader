using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply search (SupplySearch): the game's two Dijkstra functions ----

    /// <summary>
    /// A supply search (work, graph, system, start node, provinces) -> void: it clears the reached local hubs' list
    /// (mov dword ptr [r14+154h],0) and spreads supply from the start node with a binary heap of 32-byte nodes. Two
    /// functions share these bytes down to the profiler's call: the same search, but one keeps a node's flag before
    /// its distance and the other after it, which shows in the heap sift-down each one calls (the call at +0x322).
    /// </summary>
    [Signature(2)] public const string SupplySearch =
        "48 8B C4 4C 89 40 18 48 89 50 10 48 89 48 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D A8 B8 FE FF FF 48 81 EC 08 02 00 00 0F 29 70 A8 0F 29 78 98 44 0F 29 40 88 4D 8B F1 4D 8B E0 48 8D 4D C8";
}
