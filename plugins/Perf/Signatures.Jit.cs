using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- generated code for triggers and formulas (TriggerJit, FormulaJit) ----

    /// <summary>
    /// CAndTrigger::Evaluate(trigger, scope) -> whether every part holds: asks each part (vtable slot 3) and, when one
    /// fails, whether that ends the trigger (slot 2). Ends with 1.
    /// </summary>
    [Signature] public const string AndTrigger =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 63 41 14 4C 8B F2 48 8B E9 85 C0 7E 35 48 8B F0 33 DB 0F 1F 00 48 8B 45 08 49 8B D6 48 8B 3C D8 48 8B CF 48 8B 07 FF 50 18 84 C0 75 0D 48 8B 07 48 8B CF FF 50 10 84 C0 74 25 48 FF C3 48 3B DE 7C D3 B0 01";

    /// <summary>CNorTrigger::Evaluate(trigger, scope) -> whether no part holds. Ends with 1.</summary>
    [Signature] public const string NorTrigger =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 63 41 14 4C 8B F2 48 8B E9 85 C0 7E 35 48 8B F0 33 DB 0F 1F 00 48 8B 45 08 49 8B D6 48 8B 3C D8 48 8B CF 48 8B 07 FF 50 18 84 C0 74 0D 48 8B 07 48 8B CF FF 50 10 84 C0 74 25 48 FF C3 48 3B DE 7C D3 B0 01";

    /// <summary>COrTrigger::Evaluate(trigger, scope) -> whether any part holds. Ends with 0.</summary>
    [Signature] public const string OrTrigger =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 63 41 14 4C 8B F2 48 8B E9 85 C0 7E 35 48 8B F0 33 DB 0F 1F 00 48 8B 45 08 49 8B D6 48 8B 3C D8 48 8B CF 48 8B 07 FF 50 18 84 C0 74 0D 48 8B 07 48 8B CF FF 50 10 84 C0 74 25 48 FF C3 48 3B DE 7C D3 32 C0";

    /// <summary>
    /// Every trigger's own evaluation (vtable slot 3): checks the scope against the trigger's wanted scope kinds, calls
    /// the trigger's evaluation (slot 22), and notes it when trigger logging is on.
    /// </summary>
    [Signature] public const string TriggerEvaluation =
        "48 89 5C 24 08 55 56 57 48 8D AC 24 90 FE FF FF 48 81 EC 70 02 00 00 0F 29 B4 24 60 02 00 00 48 8B FA 48 8B D9";

    /// <summary>
    /// The end of CCountryTag::GetCountry(tag) -> the country with the tag: with the game state in rdi, the tag's index
    /// from the game state's table, then the game state's country array. The game has a twin lookup over another
    /// global: the one of the game state (its displacement here) tells this one.
    /// </summary>
    [Signature] public const string CountryOfTag =
        "83 3B 00 48 8B 3D 9F 25 7E 02 75 04 33 C0 EB 08 48 8B CB E8 ?? ?? ?? ?? 48 8B 5C 24 48 48 63 C8 48 8B 87 ?? ?? ?? ?? 48 8B 04 C8 48 83 C4 30 5F C3";

    /// <summary>A country tag's constructor from text (tag, text): reads the country tag manager.</summary>
    [Signature] public const string TagFromText = "40 53 56 57 48 83 EC 30 33 DB 48 8B F9 89 19 48 8B F2 48 8B 0D";

    /// <summary>CScriptedValue::Evaluate(value, out, scope, a4, a5) -> out: a constant is copied, a formula is evaluated.</summary>
    [Signature] public const string ScriptedValue =
        "48 89 5C 24 10 4C 89 4C 24 20 55 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 50 FF FF FF 48 81 EC B0 01 00 00 4D 8B E1 4D 8B E8";

    /// <summary>
    /// CScriptedValueFormula::Evaluate(formula, out, scope) -> out: the base, then each node's trigger, multiplier and
    /// addend, under a scope guard; stops early when the value is zero.
    /// </summary>
    [Signature] public const string FormulaEvaluation =
        "48 89 5C 24 18 55 56 57 41 56 41 57 48 83 EC 50 49 8B E8 48 8B FA 48 8B F1 48 8B 41 18 48 89 02 83 79 2C 00";

    /// <summary>The and trigger: slot 2 the always-false stub, slot 3 every trigger's evaluation, slot 14 any scope, slot 22 its evaluation.</summary>
    [VTable] public const string AndTriggerClass = "CAndTrigger";
    /// <summary>The or trigger: slot 22 its evaluation.</summary>
    [VTable] public const string OrTriggerClass = "COrTrigger";
    /// <summary>The scripted trigger: slot 22 its evaluation, which asks the inner trigger (at +0x60) and compares with +0x58.</summary>
    [VTable] public const string ScriptedTriggerClass = "CScriptedTrigger";
    /// <summary>Eight read-only leaf triggers (slot 22) and, for those with a target, its tag token's resolver (slot 23).</summary>
    [VTable] public const string TagTriggerClass = "CTagTrigger";
    [VTable] public const string OriginalTagTriggerClass = "COriginalTagTrigger";
    [VTable] public const string IsNeighborTriggerClass = "CIsNeighborOfTrigger";
    [VTable] public const string HasWarWithTriggerClass = "CHasWarWithTrigger";
    [VTable] public const string IsMajorTriggerClass = "CIsMajorTrigger";
    [VTable] public const string HasGovernmentTriggerClass = "CHasGovernmentTrigger";
    [VTable] public const string HasTechnologyTriggerClass = "CHasTechTrigger";
    [VTable] public const string HasIdeaTriggerClass = "CHasIdeaTrigger";
    /// <summary>The meta trigger (slots 22, 11 and 12) and the meta effect (slots 13 and 8): built while they are evaluated.</summary>
    [VTable] public const string MetaTriggerClass = "CMetaTrigger";
    [VTable] public const string MetaEffectClass = "CMetaEffect";
}
