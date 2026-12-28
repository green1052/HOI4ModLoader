using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the controller match (ControllerMatch): a state's controller against a sorted list, and two tags of one country ----

    /// <summary>
    /// A state's controller match (list holder, state) -> whether the state's owner (the tag at +0xD8) is the holder's
    /// controller: a binary search of the sorted (key, tag) pairs at +0x3E0 (the count at +0x3EC) for the owner's
    /// tag, the holder's own tag at +0x18 as the fallback, then a call to the tags' sameness.
    /// </summary>
    [Signature] public const string StateControllerMatch =
        "48 83 EC 28 44 8B 92 D8 00 00 00 4C 8B D9 48 63 91 EC 03 00 00 4C 8B 81 E0 03 00 00 4D 8D 0C D0";

    /// <summary>
    /// CCountryTag::IsSameCountry(tag, raw tag) -> whether both name one country: a debug check, then the game state's
    /// table compared by both raw tags. The match is the function's first byte.
    /// </summary>
    [Signature] public const string TagSameCountry =
        "48 89 74 24 10 57 48 83 EC 30 80 3D ?? ?? ?? ?? 00 48 8B F1 48 63 FA 0F 84 ?? ?? ?? ?? 80 3D ?? ?? ?? ?? 00 75 4F 48 83 3D ?? ?? ?? ?? 00 75 45 48 8D 05 ?? ?? ?? ?? C6 44 24 50 00 48 89 44 24 28 48 8D 15 ?? ?? ?? ?? 48 8D 44 24 50 41 B1 01 41 B8 64 04 00 00";
}
