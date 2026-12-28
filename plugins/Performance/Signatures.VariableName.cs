using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a variable's name (VariableName) ----

    /// <summary>
    /// CScriptedVariable::BuildVariableName(variable, out, scope, index) -> out: the variable's name (+0x70), then what
    /// its prefix (+0x90) evaluates to (a country's tag, a state's number, or a number with its fraction after an
    /// underscore), then a caret and the index's number or "num". The game makes a string for each part and appends it.
    /// </summary>
    [Signature] public const string VariableNameBuild =
        "48 89 5C 24 18 48 89 74 24 20 48 89 54 24 10 55 57 41 54 41 56 41 57 48 8D 6C 24 D0 48 81 EC 30 01 00 00 49 8B F1 4D 8B F0 48 8B FA 48 8B D9 C7 44 24 30 00 00 00 00 48 8D 51 70";
}
