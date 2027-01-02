using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the air wings' flag sum (AirWingFlagSum): one leaf ----

    /// <summary>
    /// A country's wings under a flag (country, mask) -> the planes of its wing groups whose definition's flags (the
    /// test [rax+disp32],rbp) meet the mask: the air data (the call at +0x14 of the function, whose .pdata entry is
    /// split) lists the bases at +0x10 (the count at +0x1C), each with the country's slot (the calls at +0x59 and
    /// +0xBB), whose groups at +0xB8 are asked for their planes (the call at +0xE0). The match is the test of the
    /// definition's flags and the call for the planes; the hook goes to the function's root.
    /// </summary>
    [Signature] public const string AirWingFlagSum =
        "48 8B 0B 48 8B 41 20 48 85 A8 ?? ?? 00 00 74 07 E8 ?? ?? ?? ?? 03 F8";
}
