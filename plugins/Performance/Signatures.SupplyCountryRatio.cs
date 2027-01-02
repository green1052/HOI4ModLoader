using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply shares to the countries (SupplyCountryRatio): the country→province supply ratio ----

    /// <summary>
    /// A country's supply shares (self): the supply system at +0x80 and the tag holder at +0x78 are taken, the count
    /// at +0x2C cleared, and the system's nodes (the array at +0xB8, the count at +0xC4) gone through. The match is
    /// the function's first byte.
    /// </summary>
    [Signature] public const string SupplyCountryRatio =
        "4C 8B DC 49 89 4B 08 56 41 55 48 81 EC D8 00 00 00 48 8B 81 80 00 00 00 33 D2 89 51 2C 48 8B 49 78 48 83 C1 08 4C 8B A8 B8 00 00 00";
}
