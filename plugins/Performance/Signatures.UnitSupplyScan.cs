using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the army's unit that needs supply (UnitSupplyScan) ----

    /// <summary>
    /// CArmy::UnitNeedSupplyScan(container) -> the first unit whose object says it needs supply (+0x338) and whose
    /// modifier (+0x130) has anything that counts: the game asks its modifier per unit through a call.
    /// </summary>
    [Signature] public const string UnitSupplyScan =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 4C 8B 71 18 48 63 41 24 49 8D 2C C6 4C 3B F5 74 5B 0F 1F 44 00 00 49 8B 06 48 8B 98 E0 01 00 00 48 63 80 EC 01 00 00 48 8D 34 C3 48 3B DE 74 33 66 0F 1F 44 00 00 48 8B 3B 48 8B 8F E0 01 00 00 48 83 B9 38 03 00 00 00 74 10 48 81 C1 30 01 00 00 E8 ?? ?? ?? ?? 84 C0 74 2F 48 83 C3 08 48 3B DE 75 D3 49 83 C6 08 4C 3B F5 75 AA 33 C0 48 8B 5C 24 30 48 8B 6C 24 38 48 8B 74 24 40 48 8B 7C 24 48 48 83 C4 20 41 5E C3 48 8B C7 EB E0";
}