using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply nodes' sort (SupplyNodeSort): one worker body ----

    /// <summary>
    /// The supply update's worker share over the supply nodes (0xD8 bytes each, the array at the owner's +0x138):
    /// each node's records (the count at +0x24, the array at +0x18) are sorted in place, then its entries (the
    /// count at +0x3C, the array at +0x30).
    /// </summary>
    [Signature] public const string SupplyNodeSort =
        "48 69 D1 D8 00 00 00 48 03 90 38 01 00 00 48 63 42 24 48 8D 0C 40 48 8D 0C CD 00 00 00 00 4C 8B 4A 18";
}
