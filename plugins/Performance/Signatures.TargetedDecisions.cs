using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the targeted decisions (TargetedDecisions): the decision manager's pass over them ----

    /// <summary>
    /// CDecisionManager::UpdateTargetedDecisions(manager) -> void: the one function that takes the address of
    /// "Decision.UpdateTargetedDecisions" for its profile scope, then reads the manager's first list.
    /// </summary>
    [Signature] public const string TargetedDecisionsUpdate =
        "48 89 4C 24 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 E1 48 81 EC 88 00 00 00 0F 29 74 24 70 48 8B F1 41 B9 01 00 00 00 4C 8D 05 ?? ?? ?? ?? 33 D2 48 8D 4D D7 E8 ?? ?? ?? ?? 90 48 8B 46 08 8B 50 08";
}
