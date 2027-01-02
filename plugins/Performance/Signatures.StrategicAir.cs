using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the strategic air's hourly worker (StrategicAirInvert): one worker ----

    /// <summary>
    /// CStrategicAirManager's hourly worker (function object) -> void: the state at +0x8 of the object holds the
    /// shared cursor (a lock xadd of the step at +0x20 takes a chunk up to the end at +0x18), and for every country
    /// of the chunk the regions (the array at +0x28, the count at +0xC) are gone through: a country whose flag (the
    /// byte at +0x9A of its 0xA0 bytes in the region's country data at +0xE0) is clear gets the first wing's (at
    /// +0xB0, the count at +0xBC) value for it. The hook turns the loops around: a chunk of countries against each
    /// region's wings at once.
    /// </summary>
    [Signature] public const string StrategicAirWorker =
        "48 8B C4 53 48 83 EC 60 48 8B 49 08 48 89 8C 24 88 00 00 00 44 8B 49 20 41 8B D9 44 8B 41 18 44 89 44 24 78 44 89 8C 24 80 00 00 00 F0 0F C1 19";
}
