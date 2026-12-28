using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the state's values (StateValues): a tag's modifier value and a resource's base amount ----

    /// <summary>
    /// CState::GetModifierValue(state, out, tag, modifier, tooltip, ..) -> out: the tag's index (0 for the tag 0) masked
    /// with the state's table mask at +0x8DC over the buckets at +0x8D0 of 0xD0 bytes, probed while the byte at +4
    /// allows for the tag or one of its country; the modifier's value is the call at +0x1EE. With a tooltip the game
    /// builds a text, which the hook leaves to it.
    /// </summary>
    [Signature] public const string StateModifierValue =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 56 41 57 48 83 EC 70 45 8B F9 49 8B F0 4C 8B F2 48 8B E9 41 83 38 00 75 04 33 C0 EB 08 48 8B CE E8 ?? ?? ?? ?? 23 85 DC 08 00 00 48 98 48 69 D8 D0 00 00 00 48 03 9D D0 08 00 00 40 B7 01 40 38 7B 04";

    /// <summary>
    /// CState::GetResourceBase(state, out, resource definition, tooltip) -> out: the state's definition at +0x30 holds
    /// 16-byte (amount, resource) pairs at +0xF8 (the count at +0x104), searched for the definition's id at +8. With a
    /// tooltip the game builds a text, which the hook leaves to it.
    /// </summary>
    [Signature] public const string StateResourceBase =
        "48 89 5C 24 10 55 56 57 41 56 41 57 48 8D 6C 24 A0 48 81 EC 60 01 00 00 49 8B F9 49 8B D8 4C 8B F2 33 F6 89 B5 90 00 00 00 48 8B 41 30 48 8B 88 F8 00 00 00";
}
