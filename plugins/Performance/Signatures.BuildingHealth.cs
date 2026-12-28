using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the building's health (BuildingHealth): one leaf ----

    /// <summary>
    /// CBuilding::GetHealthRatio(building, out) -> out: the state at +0x18, nothing (0) without one, else a call that
    /// compares the maximum and current levels (at +0x40 and +0x42), takes the damage at +0x48 over ten with the
    /// current level, and divides by the maximum with a division instruction.
    /// </summary>
    [Signature] public const string BuildingHealth =
        "40 53 48 83 EC 20 48 8B 49 18 48 8B DA 48 85 C9 74 0E E8 ?? ?? ?? ?? 48 8B C3 48 83 C4 20 5B C3 48 C7 02 00 00 00 00";
}
