using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the province's supply nodes (SupplyProvCollect): one worker body ----

    /// <summary>
    /// The supply update's collection of a province's nodes over its countries: its body loads the greatest
    /// distance (mov rdi,53E2D620FB40h) that leaves an entry out, then asks the memo's lookup (0x12B27B0) for each
    /// country's (node, country) entries. The head hooked is the function that ends where this piece begins.
    /// </summary>
    [Signature] public const string SupplyProvCollect =
        "49 89 7B D8 48 BF 40 FB 20 D6 E2 53 00 00 4D 89 73 D0";
}
