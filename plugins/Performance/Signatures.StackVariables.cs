using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a variable got, created or cleared by its name on the stack (StackVariables) ----

    /// <summary>
    /// CScriptedVariable::GetOrCreateVariable(value, variables, scope, index) -> the place of the variable's value: builds
    /// the name (+0x70, its prefix +0x90, the index given or +0xA0), evaluates the default (+0x48) when there is one,
    /// and asks the map to insert or get. Begins with the two asserts a release build keeps.
    /// </summary>
    [Signature] public const string GetOrCreateVariable =
        "48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 57 48 83 EC 60 49 8B F9 49 8B E8 48 8B F2 48 8B D9 80 3D ?? ?? ?? ?? 00 0F 84 ?? ?? ?? ?? 80 3D ?? ?? ?? ?? 00 75 57 80 79 09 00 75 0C 80 79 0A 00";

    /// <summary>
    /// CScriptedVariable::ClearVariable(value, scope, index): resolves the scope's variable map, builds the name and
    /// asks the map to take it out. The six words the resolution fills are made on the stack first.
    /// </summary>
    [Signature] public const string ClearVariable =
        "48 89 5C 24 08 48 89 74 24 10 55 57 41 56 48 8D 6C 24 B9 48 81 EC B0 00 00 00 49 8B F8 4C 8B F2 48 8B F1 33 C0 89 45 E7 89 45 7F";

    /// <summary>
    /// CVariableMap::ClearArray(variable map, key): finds the key on the map at +0x10 and takes its bucket out when
    /// it is not the end's, lowering the count.
    /// </summary>
    [Signature] public const string VarMapClearArray =
        "48 89 74 24 18 57 48 83 EC 20 48 8D 71 10 4C 8B C2 48 8B CE 48 8D 54 24 30 E8 ?? ?? ?? ?? 48 8B 7C 24 30 80 7F 04 FF";
}
