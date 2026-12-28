using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the navy's and the states' pathfinders (Pathfind) ----

    /// <summary>
    /// FindNavalPath(start, goal, out path, number of provinces, naval context): the game's own A* over the map's provinces
    /// with its eight-byte heap; it calls the traverse check for every edge and the path's reconstruction when the goal
    /// comes out. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string NavalPath =
        "48 89 5C 24 20 4C 89 44 24 18 48 89 54 24 10 55 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 E1 48 81 EC 90 00 00 00 41 8B D9 48 8B FA 4C 8B F9 48 85 C9";

    /// <summary>
    /// FindStatePath(memory, starts, target, out path, most states, most depth, context, edge check) -> whether a way was
    /// found: the game's own A* from states to a state. Three searches share its first bytes and differ in two jumps: the
    /// match is the function's first bytes up to them.
    /// </summary>
    [Signature] public const string StatePath =
        "48 8B C4 48 89 58 08 4C 89 48 20 4C 89 40 18 55 56 57 41 54 41 55 41 56 41 57 48 8D 68 C1 48 81 EC E0 00 00 00 0F 29 70 B8 0F 29 78 A8 49 8B F8 4C 8B EA 8B 5D 67 8B 42 0C 85 C0 0F 84 42 08 00 00 4D 85 C0 0F 84 39 08 00 00";

    /// <summary>
    /// CanPassStateOwner(self, state, context) -> whether a fleet may enter the state: its owner's tag (at 0xCC) against the
    /// context's two (at 0x30 and 0x34). FindStatePath's caller hands its address to the search as the edge check. The match
    /// is the function's first bytes.
    /// </summary>
    [Signature] public const string StatePasses =
        "4C 8B DC 53 56 57 41 54 41 55 41 56 41 57 48 83 EC 30 41 8B 48 30 48 8D BA CC 00 00 00 8B 17 41 8B 40 34 41 89 4B 20 41 89 43 18 3B CA 0F 84 E2 02 00 00";
}
