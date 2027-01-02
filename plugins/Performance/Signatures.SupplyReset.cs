using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply system's reset (SupplyReset): the sparse maps and the update's work ----

    /// <summary>
    /// A supply sparse map's reset (map): the entries at +0x18 (0xD8 bytes each, the count at +0x24) have their
    /// province indexes (the index map at +0) marked missing, then the game's clear runs. The match is the function's
    /// first byte.
    /// </summary>
    [Signature] public const string SupplyResetSparse =
        "48 89 5C 24 20 56 41 54 41 55 41 56 41 57 48 83 EC 30";

    /// <summary>
    /// The supply update's work reset (work): the sparse map at +0x40 is reset, the list at +0xB8 cleared and the
    /// counters zeroed. The match is inside the function, after its two calls.
    /// </summary>
    [Signature] public const string SupplyResetWork =
        "33 F6 48 8D 8B A8 02 00 00 89 B3 CC 02 00 00 33 D2";
}
