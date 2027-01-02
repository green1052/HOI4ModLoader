using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a country's air score (AirScore): one leaf ----

    /// <summary>
    /// CCountry::CalcAirScore(country, out, tooltip) -> out: the country's air data (the two calls at +0x35 and +0x4D,
    /// to the same function) holds the air bases at +0x10 (the count at +0x1C); each base whose slot for the country's
    /// tag (the raw tag at +8, its index against the count at +0x3C, the array at +0x30) exists (the calls at +0x9A
    /// and +0x104) has its wing groups at +0xB8 of the slot, and every wing's stat 0x33 (the call at +0x156) times
    /// its planes at +0x7C is summed; the sum times the multiplier (the imul rbx,[rip+disp32]) over 100000 is the
    /// score. With a tooltip the game builds a text, which the hook leaves to it.
    /// </summary>
    [Signature] public const string CountryAirScore =
        "48 89 5C 24 08 4C 89 44 24 18 48 89 54 24 10 55 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 D9 48 81 EC E0 00 00 00 4D 8B F8 4C 8B F2 48 8B F9 33 F6 89 74 24 30 E8 ?? ?? ?? ?? 48 85 C0 75 08 49";
}
