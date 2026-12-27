using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the equipment stockpile (EquipStockpile): its all zero and its amount of an equipment ----

    /// <summary>
    /// CEquipmentStockpile::IsAllZero(stockpile) -> whether no pair holds anything: walks the pairs' second
    /// (how many), and gives 1 for an empty one.
    /// </summary>
    [Signature] public const string StockpileAllZero =
        "48 63 41 14 85 C0 7E 1F 4C 8B C0 33 D2 48 8B 41 08 48 83 C0 08 48 83 38 00 75 0F 48 FF C2 48 83 C0 10 49 3B D0 7C EE B0 01 C3";

    /// <summary>
    /// CEquipmentStockpile::GetAmount(stockpile, out, equipment) -> out: the equipment's archetype (mov r9,[rax+field])
    /// must count, then the first pair with it gives its amount.
    /// </summary>
    [Signature] public const string StockpileAmount =
        "4D 8B 88 ?? ?? ?? ?? 41 80 79 10 00 74 2B 48 63 41 14 45 33 C0 85 C0 7E 20 4C 8B 59 08 4C 8B D0 49 8B C3 33 C9 4C 39 08 74 1A";
}
