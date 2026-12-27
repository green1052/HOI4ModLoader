using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the open list's queue wrap (OpenListQueue): two ring indices of the pathfinder's open list ----

    /// <summary>
    /// The pathfinder's open list: the head index (r14d) moved on by a signed remainder by the capacity (r15d),
    /// the first of three such places in the function, followed by the tail index's.
    /// </summary>
    [Signature] public const string OpenListRing =
        "44 8B 75 A0 8B 75 9C 44 8B 7D 98 49 63 CE 48 8B 45 90 44 89 24 88 41 8D 46 01 85 C0 79 0E F7 D8 99 41 F7 FF 45 8B F7 44 2B F2 EB 07 99 41 F7 FF 44 8B F2 44 89 75 A0";

    /// <summary>The same function's later part: the head index moved on once more, with the tail's after it.</summary>
    [Signature] public const string OpenListRingSecond =
        "8B 75 9C 44 8B 7D 98 49 63 CE 48 8B 45 90 8B 54 24 68 89 14 88 41 8D 46 01 85 C0 79 0E F7 D8 99 41 F7 FF 45 8B F7 44 2B F2 EB 07 99 41 F7 FF 44 8B F2 44 89 75 A0";
}
