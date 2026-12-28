using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply search's witness (SupplyWitness): the rail maps' rebuild and the supply's update ----

    /// <summary>
    /// RebuildHubRailGraph (province, rail map) -> void: it empties a province's rail map of its routes and fills it
    /// again from one rail search, of which it is the only caller. Its two callers are the per-hub loops of the supply
    /// update.
    /// </summary>
    [Signature] public const string SupplyRebuildHubRail =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 40 48 8B FA 8B F1 48 8B 5A 08 8B 42 10 33 ED 85 C0";

    /// <summary>
    /// CSupplySystem::UpdateSupply (supply system, incremental) -> void: the supply update that shares the rail maps'
    /// rebuild and the countries' supply searches out over the task threads. Its second argument, a byte, is stored
    /// at [rax+10h] before the pushes; the system's byte at 0x180 is the first thing read.
    /// </summary>
    [Signature] public const string SupplyUpdate =
        "48 8B C4 88 50 10 48 89 48 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 98 48 81 EC 68 01 00 00 0F 29 70 A8 0F 29 78 98 4C 8B F9 80 B9 80 01 00 00 00";
}
