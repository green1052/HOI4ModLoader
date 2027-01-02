using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the weather's hourly value (WeatherMath): one leaf ----

    /// <summary>
    /// A weather region's hourly value (region, id, vector, hour) -> void: the hour of the day (the magic division by
    /// 24 at +0x16) names the row of 24 bytes at the region's start, whose product with the vector over 100000, less
    /// the constant (the sub r8,[rip+disp32]) and times the multiplier (the imul r8,[rip+disp32]) over 100000, is
    /// clamped to 0..100000 at +0x240; the phase at +0x248 with the day's fraction gives the int at +0x260 through a
    /// division instruction; a changed value clears the modifier at +0x280 (the call at +0x1B5) and adds the value
    /// (the calls at +0x1C4 and +0x1EA), and the byte at [rip+disp32] at +0x1FD lets the game log it.
    /// </summary>
    [Signature] public const string WeatherHourly =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 70 8B EA B8 AB AA AA 2A 41 F7 E9 4D 8B D0 48 8B F9 C1 FA 02 48 B9 01 00 00 00 00 00 00 80";
}
