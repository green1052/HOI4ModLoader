using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the state's resource output (StateResourceOutput): one leaf ----

    /// <summary>
    /// CState::GetResourceOutputCalc(state, out, resource id, ratio, scale, use the small slot) -> out: the resource's
    /// base in the array at +0x2A0 (the count at +0x2AC, two longs per resource) and its factor in the array at +0x90
    /// or +0x140, both by twice the id; the factor times the scale and the state's value at +0x3D8, over 100000 each
    /// time, is added to the base and the sum times the ratio; for the game static's fuel resource (the call at +0x98,
    /// then the int at +0xD8 of the object at +0x60) the base is scaled by the owner's modifier (0xDD) first, asked
    /// through the call to CModifier::GetValue. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string StateResourceOutput =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 54 41 56 41 57 48 83 EC 20 4C 8B F2 49 63 E8 4C 8B F9 49 8B F1 4C 8B 4C 24 60 B9 40 01 00 00 49 BC 09 E1 D1 C6 11 6B F1 29 4C 8B D5 4D 03 D2 B8 90 00 00 00 80 7C 24 68 00 49 8B 9F A0 02 00 00";
}
