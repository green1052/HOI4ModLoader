using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the game state's find in an int array (Int32ArrayFind) ----

    /// <summary>
    /// CGameState::FindInt32(self, target) -> the target for an empty array (the count at +0x34C), else the index of
    /// the target in the array at +0x340 or 0: a walk one int at a time, then a debug break with a message. The match
    /// is the whole walk up to the break.
    /// </summary>
    [Signature] public const string GsFindInt32Arr =
        "48 83 EC 38 48 63 81 4C 03 00 00 44 8B C2 4C 8B D1 85 C0 75 07 8B C2 48 83 C4 38 C3 33 D2 85 C0 7E 21 4C 8B C8 8B CA 49 8B 82 40 03 00 00 66 90 44 39 00 74 6C FF C2 48 FF C1 48 83 C0 04 49 3B C9 7C ED";
}
