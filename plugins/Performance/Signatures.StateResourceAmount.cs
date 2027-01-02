using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the state's resource amount and export (StateResourceAmount): two leaves ----

    /// <summary>
    /// CState::GetResourceAmount(state, out, resource definition, tooltip) -> out: the definition's base through the
    /// call to CState::GetResourceBase, then the state's own modifier (at +0x558) asked for the definition's ids at
    /// +0xF0 (while the state's byte at +0x1B4 is set) and +0xF4 and for a local id (the mov r8d at +0x409, before
    /// the call at +0x417), and the resource's entry in the array at +0x1C0. With a tooltip the game builds a text,
    /// which the hook leaves to it.
    /// </summary>
    [Signature] public const string StateResourceAmount =
        "48 89 5C 24 18 48 89 54 24 10 55 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 70 FF FF FF 48 81 EC 90 01 00 00 4D 8B F9 4D 8B E8 48 8B F9 45 33 F6 41 8B C6 89 85 D0 00 00 00 89 85 E8 00 00 00 48 8D 55 B8 E8 ?? ?? ?? ?? 4C 8D A7 58 05 00 00 44 38 B7 B4 01 00 00";

    /// <summary>
    /// The export of a resource from a state (holder, out, resource definition, ratio, factor, scale) -> out: the
    /// holder's controller is matched against the resource first (the call at +0x1B, no export without a match), then
    /// the state at +0x80 is asked for its extra resource (the call at +0x72, its flags at +0x8BC and +0x1B5) and the
    /// output is worked out (the call at +0xAF, the small slot) before the arithmetic; the modifier's value for the
    /// definition's id at +0xFC is taken off last (the call at +0x111).
    /// </summary>
    [Signature] public const string StateResourceExport =
        "40 53 55 56 41 56 41 57 48 83 EC 40 4C 8B F2 49 8B D9 49 8B D0 4D 8B F8 48 8B E9 E8 ?? ?? ?? ?? 33 F6 84 C0 75 12";
}
