using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the enemies' areas (TheatreBatch): the rebuild that a province's new controller asks for, and the peace conference around it ----

    /// <summary>
    /// The rebuild of the enemies' areas that were marked dirty (no arguments): a byte asks for all of it; otherwise,
    /// for each marked manager the provinces queued at +0x578 (the count at +0x584) are taken out of their areas, each
    /// manager's areas are made over (in parallel from four on) and their provinces registered, and the marks cleared.
    /// CProvince::SetController asks for it after each province. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string EnemiesRebuildDirty =
        "40 53 55 56 57 41 54 41 56 41 57 48 81 EC A0 00 00 00 0F 29 B4 24 90 00 00 00 80 3D ?? ?? ?? ?? 00 74 11 C6 05 ?? ?? ?? ?? 00 E8 ?? ?? ?? ?? E9";

    /// <summary>
    /// CPeaceConference::ApplyTreaty(conference): a peace conference's treaty is written out, under the profile name
    /// "PEACE_TREATY_THREAT"; among what it calls is the conference's on-actions. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string PeaceApplyTreaty =
        "48 89 4C 24 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 98 FE FF FF 48 81 EC 68 02 00 00 4C 8B F9 33 C0 89 85 C8 01 00 00 89 85 B8 01 00";

    /// <summary>
    /// CPeaceConference::OnActions(conference): the conference's on-actions are fired, first "on_peaceconference_ended".
    /// The match is the function's first bytes.
    /// </summary>
    [Signature] public const string PeaceOnActions =
        "48 89 5C 24 20 48 89 4C 24 08 55 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 50 FF FF FF 48 81 EC B0 01 00 00 4C 8B E9 E8 ?? ?? ?? ?? 48 8B D8 0F";
}
