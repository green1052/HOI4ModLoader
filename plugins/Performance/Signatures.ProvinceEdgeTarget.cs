using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the province edge's target (ProvinceEdgeTarget) ----

    /// <summary>
    /// CProvince::GetEdgeTarget(province, index) -> the province: debug checks (the assert flags, the thread's context),
    /// then the province's +0xB8 object's array at +0x70 read at the index's 48-byte edge for the id at +8, and the
    /// game state's (+8) first virtual call with it. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string ProvinceEdgeTarget =
        "48 89 74 24 18 57 48 83 EC 30 80 3D ?? ?? ?? ?? 00 48 8B F1 48 63 FA 0F 84 ?? ?? ?? ?? 80 3D ?? ?? ?? ?? 00 75 4F 48 83 3D ?? ?? ?? ?? 00 75 45";
}
