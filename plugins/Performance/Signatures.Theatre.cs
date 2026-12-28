using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the theatre bundle (TheatreBatch): the game's BeginBundle and EndBundle, and what runs inside one ----

    /// <summary>
    /// CTheatreManager::BeginBundle(): raises the manager's two counters (+0x40 and +0xB0 of its block), after
    /// checking that neither is negative.
    /// </summary>
    [Signature] public const string TheatreBeginBundle =
        "48 83 EC 38 80 3D ?? ?? ?? ?? 00 74 60 80 3D ?? ?? ?? ?? 00 75 57 83 3D ?? ?? ?? ?? 00 7C 09 83 3D ?? ?? ?? ?? 00 7D 45";

    /// <summary>
    /// CTheatreManager::EndBundle(): lowers the two counters and, once one is below 1, rebuilds the theatres from all
    /// the changes that piled up ("theatremanager.endbundle") and clears them.
    /// </summary>
    [Signature] public const string TheatreEndBundle =
        "40 53 48 83 EC 40 8B 0D ?? ?? ?? ?? FF C9 89 0D ?? ?? ?? ?? 8B 05 ?? ?? ?? ?? FF C8 89 05";

    /// <summary>CEvent::ExecImmediate(event, scope): an event fired at once (under the scope name "immediate"). Two sibling functions share its start.</summary>
    [Signature(Anchor = "immediate")] public const string EventExecImmediate =
        "48 89 5C 24 08 57 48 83 EC 30 48 8B FA 48 8B D9 48 8D 51 18 33 C0 48 85 C9 48 0F 44 D0 41 B9 02 00 00 00 4C 8D 05";

    /// <summary>CSelectEventOptionCommand::Execute(command, a2, a3, a4) -> whether it is done: an event option is chosen.</summary>
    [Signature] public const string SelectEventOption =
        "40 55 53 56 57 41 54 41 56 41 57 48 8D AC 24 20 FF FF FF 48 81 EC E0 01 00 00 0F 29 B4 24 D0 01 00 00";

    /// <summary>
    /// A peace conference returns the occupation of one country's provinces to another: for each of the first
    /// country's states and then the second's, the state's occupation is returned (the other callee, twice).
    /// </summary>
    [Signature] public const string PeaceReturnOccupation =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 56 41 57 48 83 EC 20 45 0F B6 F1 49 8B F8 0F B6 F2 48 8B E9 E8";

    /// <summary>CState::ReturnOccupation(state, tag, flag): a state's occupation is returned to the country with the tag.</summary>
    [Signature] public const string StateReturnOccupation =
        "4C 8B DC 45 88 43 18 49 89 4B 08 53 55 41 57 48 83 EC 60 48 63 41 24 4C 8B FA 49 89 7B E0 41 0F";

    /// <summary>CState::SetController(state, tag, update provinces, flag): a state's controller is set (logged as " NewController:").</summary>
    [Signature] public const string StateSetController =
        "48 8B C4 48 89 58 18 89 50 10 55 56 57 41 54 41 55 41 56 41 57 48 8D A8 E8 FD FF FF 48 81 EC E0";
}
