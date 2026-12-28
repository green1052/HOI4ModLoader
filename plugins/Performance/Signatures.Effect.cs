using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- an effect's execution (EffectChain) ----

    /// <summary>
    /// CEffect::Execute(effect, scope): names a profile region after the effect, refuses while the game state's +0xA3A
    /// is set, checks the scope against the effect's wanted scopes, makes a scope guard, calls the effect's own
    /// execution (vtable slot 13) and destroys the guard.
    /// </summary>
    [Signature] public const string EffectExecute =
        "48 8B C4 48 89 58 08 48 89 70 10 55 57 41 56 48 8D A8 78 FE FF FF 48 81 EC 70 02 00 00 0F 29 70";

    /// <summary>
    /// CScriptedEffectList::Execute(list, scope): each child effect (pointers at +8, their count at +0x14) is executed
    /// through its vtable's slot 12.
    /// </summary>
    [Signature] public const string ScriptedEffectList =
        "48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48 63 71 14 48 8B EA 48 8B F9 48 85 F6 7E 30 48 89 5C 24 30 33 DB";
}
