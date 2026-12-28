using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the trade coalescer (TradeCoalescer): a state's trade update, an on-action's firing, a for-each loop's effect and the offsite building's effect ----

    /// <summary>
    /// CState::UpdateCountryTrade(state) -> void: up to five calls on the state's owner country (+0x11F8), each behind
    /// a check of the count at +0x484.
    /// </summary>
    [Signature] public const string UpdateCountryTrade =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 8D B9 84 04 00 00 48 8B F1 83 3F 00 48 8D 99 F8 11 00 00 7E 11 48 8B 0B E8 ?? ?? ?? ?? 48 8D AE 84 04 00 00 EB 03 48 8B EF 83 3F 00 4C 8B F7 7E 0B";

    /// <summary>
    /// COnActions::Fire(manager, on_action, scope, ignore_game_running) -> void: fires the on-action's events and then
    /// its own effects on the scope.
    /// </summary>
    [Signature] public const string OnActionsFire =
        "48 89 5C 24 08 48 89 74 24 10 48 89 7C 24 18 55 41 54 41 55 41 56 41 57 48 8D AC 24 50 FF FF FF 48 81 EC B0 01 00 00 49 8B F8 4C 8B F2 45 33 E4";

    /// <summary>CForEachScopeEffect: its vtable's slot 13 is the loop over the scopes, running its effects on each.</summary>
    [VTable] public const string ForEachScopeEffectClass = "CForEachScopeEffect";

    /// <summary>
    /// CAddOffsiteBuildingEffect: its vtable's slot 13 adds the levels one at a time. The class is in an anonymous
    /// namespace, so the name carries it.
    /// </summary>
    [VTable] public const string OffsiteBuildingEffectClass = "CAddOffsiteBuildingEffect@?A0xc6e80e4a";
}
