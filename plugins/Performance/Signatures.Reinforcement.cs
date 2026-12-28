using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the reinforcement handler's hourly update (Reinforcement) ----

    /// <summary>
    /// CReinforcementHandler::HourlyUpdate(self): asks its owner (at 8) whether it may update, then looks at the
    /// requests at 0x44. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string ReinforcementHourlyUpdate =
        "40 56 48 83 EC 70 48 8B F1 48 8B 49 08 E8 ?? ?? ?? ?? 84 C0 0F 84 ?? ?? ?? ?? 83 7E 44 00 48 89 BC 24 98 00 00 00 48 8D 7E 10";
}
