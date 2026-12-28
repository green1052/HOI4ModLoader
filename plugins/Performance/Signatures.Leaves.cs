using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the leaves asked all the time (LeafBypass): a tag's index, the country of a tag's twin, a cached trade influence, a sparse map's entry ----

    /// <summary>
    /// CCountryTag::GetIndex(tag) -> the tag's index: the game state compared with null, then the tag itself when there
    /// is none; otherwise (after a debug check) the game state's table by the raw tag. The main country-of-tag lookup
    /// is <see cref="CountryOfTag"/>, whose function starts at the match's function.
    /// </summary>
    [Signature] public const string LeafTagIndex =
        "40 53 48 83 EC 30 48 83 3D ?? ?? ?? ?? 00 48 8B D9 75 08 8B 01 48 83 C4 30 5B C3";

    /// <summary>
    /// The game's second CCountryTag::GetCountry(tag) -> the country: the same checks as the one <see cref="CountryOfTag"/>
    /// ends (its debug message has the id 0x45B where the other's has 0x464), then the game state's country array by
    /// the tag's index. The match is the function's first byte.
    /// </summary>
    [Signature] public const string LeafCountryOfTagTwin =
        "48 89 5C 24 10 57 48 83 EC 30 80 3D ?? ?? ?? ?? 00 48 8B D9 0F 84 ?? ?? ?? ?? 80 3D ?? ?? ?? ?? 00 75 4F 48 83 3D ?? ?? ?? ?? 00 75 45 48 8D 05 ?? ?? ?? ?? C6 44 24 40 00 48 89 44 24 28 48 8D 15 ?? ?? ?? ?? 48 8D 44 24 40 41 B1 01 41 B8 5B 04 00 00";

    /// <summary>
    /// CCountry::GetCachedTradeInfluence(country, out, tag) -> out: the count at +0xFC compared with 0 (a debug break
    /// with a message when nothing is cached), then the array at +0xF0 by the tag's index (+4).
    /// </summary>
    [Signature] public const string LeafTradeInfluence =
        "40 53 48 83 EC 30 83 B9 FC 00 00 00 00 48 8B DA 48 8B C1 75 67";

    /// <summary>
    /// CSupplySystem's sparse map lookup (map, province) -> the province's entry of 0xD8 bytes: the index map at +0
    /// by the province, a negative slot going on to the insertion, otherwise the entry array at +0x18 by the slot.
    /// </summary>
    [Signature] public const string LeafSparseLookup =
        "40 55 41 56 41 57 48 83 EC 30 48 63 EA 4C 8B F9 48 8B 11 48 63 04 AA 85 C0 78 15 48 69 C0 D8 00 00 00 48 03 41 18";
}
