using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the countries' armies' hourly loop (ArmyLoopShield) ----

    /// <summary>
    /// The loop of CCountry's hourly update over the country's armies: the list (at +0x290) and its count (at +0x29C)
    /// read, the end made and compared with the start, and the loop jumped over when there is none. The match is the
    /// loop's head.
    /// </summary>
    [Signature] public const string CountryArmyLoop =
        "48 8B B3 90 02 00 00 48 63 83 9C 02 00 00 4C 8D 34 C6 49 3B F6 74";
}
