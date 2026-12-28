using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply's greatest node value (SupplyMaxValue) ----

    /// <summary>
    /// The greatest of a province list's nodes' values(supply system, out, province list) -> out: zeroed at once,
    /// the list's provinces (the pointers at 0x18, the count at 0x24) each looked up in the system's part at 0x80
    /// by the int at 0xA4 of the province. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string SupplyGreatestNodeValue =
        "48 89 5C 24 10 56 48 83 EC 10 48 8B 99 80 00 00 00 4C 8B DA 48 C7 02 00 00 00 00";
}
