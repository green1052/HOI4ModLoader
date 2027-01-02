using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the scripted diplomacy's empty answers (ScriptedDiplo) ----

    /// <summary>
    /// CScriptedDiplomaticAction's vtable: slot 34 asks whether the action is available, slot 39 whether it is shown
    /// with a tooltip, and slot 60 whether it is affordable.
    /// </summary>
    [VTable] public const string ScriptedDiploAction = "CScriptedDiplomaticAction";
}
