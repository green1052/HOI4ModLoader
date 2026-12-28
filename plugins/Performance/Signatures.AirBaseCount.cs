using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the air bases' plane count (AirBaseCount): one leaf ----

    /// <summary>
    /// CCountry::GetAirBaseCount(self) -> the planes in the country's air bases: the bases at +0x48 (the count at +0x54)
    /// and each one's wing groups at +0xB8 (the count at +0xC4) are walked, and every group is asked for its planes
    /// through a call.
    /// </summary>
    [Signature] public const string AirBaseCount =
        "48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 8B 71 48 33 FF 48 63 41 54 4C 8D 34 C6 49 3B F6 74 53 48 89 5C 24 30 48 89 6C 24 38 0F 1F 00 48 8B 06 48 8B 98 B8 00 00 00 48 63 80 C4 00 00 00";
}
