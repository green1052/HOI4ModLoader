using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a resource's override (ResourceOverride): the lookup under two ids, and the country's resources ----

    /// <summary>
    /// The value under two ids in a country's resource list (list, out, building id, resource id) -> out: the list's
    /// entries of 0x20 bytes (at +0x7A0, the count at +0x7AC) hold the building's id at +0 and its (resource id, value)
    /// pairs (at +8, the count at +0x14). The game copies each entry's pairs to an array on the heap before it looks
    /// through them; the match is the loop's first bytes at +0x40, and the hook goes to the function's start.
    /// </summary>
    [Signature] public const string ResourceOverrideLookup =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 54 41 55 41 56 41 57 48 83 EC 50 48 63 81 AC 07 00 00 41 8B E9 41 8B D8 4C 8B FA 4C 8B E9 85 C0 0F 8E A6 00 00 00 33 F6 4C 8B E0 45 33 F6 90 49 8B BD A0 07 00 00 48 8D 4C 24 38 0F 57 C0 0F 11 44 24 38 42 8B 04 37 89 44 24 30";

    /// <summary>
    /// A country's resources from its building items (self, tag, out array) -> void: each item at +0x38 (the count at
    /// +0x44) with a level at +0x42 is asked whether it is an active resource (the call at +0x76, the country's list
    /// object at +0x11F8) and its definition's (resource id, value) pairs (at +0x1F8, the count at +0x204) are added,
    /// by 16 bytes per resource id, to the array at +8 of the out array; an active one asks the lookup (the call at
    /// +0xD1) for each pair first.
    /// </summary>
    [Signature] public const string CountryResourceCalc =
        "48 89 4C 24 08 56 57 41 54 48 83 EC 60 48 8B F1 4D 8B E0 48 8B CA E8 ?? ?? ?? ?? 33 FF 89 BC 24 98 00 00 00 4C 8B 80 F8 11 00 00 4C 89 44 24 28 39 7E 44 0F 8E";
}
