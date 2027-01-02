using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a decision category's alert (DecisionBuckets) ----

    /// <summary>
    /// The update of a decision category's alert icon (category widget, icon widget) -> void: the icon's virtual at
    /// 0x248 asked first, then the category's data at +0x600 read (bytes 0x38 and 0xD08), then the player's decision
    /// manager's decisions asked one by one, the first that can be taken clearing the icon.
    /// </summary>
    [Signature] public const string DecisionAlert =
        "40 56 57 48 83 EC 38 48 8B 02 48 8B F1 48 8B CA 48 8B FA FF 90 48 02 00 00 84 C0 0F 85 BD 01 00 00 48 8B 86 00 06 00 00 80 78 38 00 74 20";

    /// <summary>CDecisionManager::RebuildAvailableDecisions(self) -> void: every decision of the database that passes its checks is put into the manager's decisions.</summary>
    [Signature] public const string DecisionRebuild = "40 55 56 57 48 83 EC 30 48 8B F1 C7 41 44 00 00 00 00 E8";

    /// <summary>CDecisionManager::Clear(self) -> void: the manager's decisions are released one by one.</summary>
    [Signature] public const string DecisionClear = "48 89 5C 24 20 56 57 41 54 48 83 EC 20 65 48 8B 04 25 58 00 00 00 48 8B D9 8B 0D ?? ?? ?? ?? 48 89 6C 24 40 BA EC 20 00 00 48 8B 2C C8 48 03 EA 8B 45 00";

    /// <summary>CDecisionManager::~CDecisionManager(self, flags) -> self: the manager's arrays are freed and its counts zeroed.</summary>
    [Signature] public const string DecisionDtor =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 8B F2 48 8B D9 48 8D 05 ?? ?? ?? ?? 48 89 01 E8 ?? ?? ?? ?? 48 8D 8B F0 00 00 00";
}
