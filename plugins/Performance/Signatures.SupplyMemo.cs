using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply memo (SupplyMemo): a province's distance to a country's supply nodes ----

    /// <summary>
    /// SupplyMemoLookup(supply system, out, province, tag, memo map) -> out: the province's entry in the memo map is
    /// made with -100000 (CFixedPoint negates its int), and while it holds that, the least of the country's nodes'
    /// distances plus the province's distance to them is worked out over the pairs at +0x30 of the province's record.
    /// </summary>
    [Signature] public const string SupplyMemoLookup =
        "44 89 44 24 18 48 89 54 24 10 41 54 41 55 41 56 41 57 48 83 EC 78 4C 8B E2 4C 8B E9 BA A0 86 01 00 48 8D 4C 24 38 4D 8B F9 E8 ?? ?? ?? ?? 4C 8D 8C 24 B0 00 00 00 48 8D 54 24 48 4C 8B 00 4C 89";
}
