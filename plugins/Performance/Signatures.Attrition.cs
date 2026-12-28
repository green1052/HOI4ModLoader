using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the armies' attrition (AttritionLoss) ----

    /// <summary>
    /// CArmy::ApplyAttrition(army): its attrition (at 0x438) must be positive and its combat's (at 0x3B8) byte at
    /// 0x234 zero; then the multiplier is chosen by the int at 0x20C. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string ArmyAttrition =
        "40 57 48 83 EC 70 48 8B F9 48 8B 89 38 04 00 00 48 85 C9 0F 8E ?? ?? ?? ?? 48 8B 87 B8 03 00 00 48 85 C0 74 0D 80 B8 34 02 00 00 00";
}
