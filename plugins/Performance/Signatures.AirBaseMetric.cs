using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the air base metric (AirBaseMetric): one virtual ----

    /// <summary>
    /// An air base widget's metric (widget, out value, out scaled) -> the value: nothing (0) without the object at
    /// +0x1E0 or while the object at its +0xB8 has not its byte at +0xD2's lowest bit, or while the widget's two flags
    /// (the calls at +0x46 and +0x53, two leaves reading the bytes at +0x24C and +0x24D of the widget less 0x10) are
    /// set; else the owner's virtual at +0x1B0 of its vtable gives the value, which goes to the widget's long at
    /// +0x78 with its int at +0x70 set to 1, and times the multiplier (the imul rdx,[rip+disp32]) over 100000 to the
    /// second out. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string AirBaseMetric =
        "48 89 5C 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 8B 81 E0 01 00 00 4D 8B F0 48 8B DA 48 8B F9 48 85 C0 0F 84 A4 00 00 00 48 8B 80 B8 00 00 00";
}
