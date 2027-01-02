using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the is-in-array trigger (IsInArray) ----

    /// <summary>
    /// CIsInArrayTrigger::Evaluate(trigger, scope) -> whether the array holds the target: asks the size (trigger+0x128)
    /// and the target (+0x1F8), then each element's value (+0x58) under an index scope, until one is the target.
    /// </summary>
    [Signature] public const string IsInArrayTrigger =
        "48 89 5C 24 10 55 56 57 48 81 EC 00 01 00 00 48 8B EA 48 8B F1 48 81 C1 28 01 00 00 C6 44 24 20 00 45 33 C9 4C 8B C2 48 8D 94 24 20 01 00 00 E8";
}
