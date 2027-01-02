using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the AI's role templates (AiRoleTemplates) ----

    /// <summary>
    /// The AI's best division template for a role: the owner's sub-object is asked for its DLC state (the function's
    /// third and fourth calls), the country's DLC flag is compared with 0 and the self's template count is read; the
    /// match is in the loop's head, right before the templates are walked.
    /// </summary>
    [Signature] public const string AiRoleTemplateScore =
        "49 8B 4E 08 48 8B 11 FF 52 08 48 8B C8 E8 ?? ?? ?? ?? 48 8B C8 E8 ?? ?? ?? ?? 4C 39 A0 ?? ?? ?? 00 49 63 86 7C 03 00 00 0F 84 ?? ?? ?? ?? 45 0F 28 C1 49 8B 8E 70 03 00 00";
}
