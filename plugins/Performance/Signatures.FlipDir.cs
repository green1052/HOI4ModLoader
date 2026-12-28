using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the direction flip (FlipDir): one small leaf ----

    /// <summary>
    /// The direction flip (direction) -> the opposite direction: 2 gives 0, 1 gives 1, 0 gives 2, and anything
    /// else goes through a debug break with a message (id 0x208) before it gives 1.
    /// </summary>
    [Signature] public const string FlipDir =
        "48 83 EC 38 83 F9 02 75 07 33 C0 48 83 C4 38 C3 83 F9 01 74 65 85 C9 75 0A B8 02 00 00 00";
}
