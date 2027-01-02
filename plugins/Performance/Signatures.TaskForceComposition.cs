using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the task forces' compositions (TaskForceComposition): three functions ----

    /// <summary>
    /// The subtraction of one task force composition from another (lhs, out, rhs) at 0x1A26A90: the left side's entries
    /// copied into an array made on the stack (its initialisation the first call), each of the right side's subtracted
    /// from them, and a result made of those left with a count (the composition's vtable, four arrays initialised, each
    /// entry emplaced). The match is the function's first bytes.
    /// </summary>
    [Signature] public const string TfCompositionSubtract =
        "48 89 5C 24 08 48 89 6C 24 18 48 89 54 24 10 56 57 41 54 41 56 41 57 48 83 EC 40 48 8B D9 0F 57 C0 33 C0 48 8D 4C 24 28";

    /// <summary>
    /// A naval mission's check of its task force's composition at 0x1043280: the task force at +8, its int at +0x4A4
    /// compared with 0, then the holder of its compositions asked and the subtraction called on its two compositions.
    /// The match is the function's first bytes.
    /// </summary>
    [Signature] public const string TfMissionCheck =
        "48 89 5C 24 10 48 89 7C 24 18 55 48 8D 6C 24 D0 48 81 EC 30 01 00 00 48 8B D9 33 FF 48 8B 49 08 39 B9 A4 04 00 00 0F 85";

    /// <summary>
    /// The search for the task forces to reinforce a source from at 0x103A850: out array, the fleets' array and the
    /// source (out, fleets, source): the out array initialised (the first call), then the source's holder of compositions
    /// asked (the second). The match is the function's first bytes.
    /// </summary>
    [Signature] public const string TfReinforcementSearch =
        "48 8B C4 4C 89 40 18 48 89 48 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D 68 A1 48 81 EC C8 00 00 00 0F 29 70 A8 49 8B F8 48 8B DA 4C 8B F1";
}
