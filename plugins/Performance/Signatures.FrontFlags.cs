using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the fronts' flags (FrontFlags) ----

    /// <summary>
    /// CFront::UpdateFrontFlags(self) (the class is a guess: the function has no RTTI) -> the list at +0x118 of the
    /// fronts (0x38 bytes each, at +0x88, their count at +0x94) from the second on that have a province whose node
    /// (the table at +0x70, 0x38 bytes each) is flagged; each province's word gets the flags of its node's bytes at
    /// +0x30 and +0x31, and the front's own bytes at +0x30 and +0x31 count them.
    /// </summary>
    [Signature] public const string FrontFlags =
        "40 55 41 54 41 57 48 83 EC 30 45 33 E4 41 BF 01 00 00 00 48 8B E9 44 89 A1 24 01 00 00 44 39 B9 94 00 00 00";
}
