using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the blocking order (BlockingOrder): a unit's orders against the kind 0x380A ----

    /// <summary>
    /// Whether a unit's orders block something (unit, mode) -> whether: the int at +0xA4 with mode 0 says yes; else
    /// the orders at +0x20 (the count at +0x2C) are walked for the kind 0x380A at +8, and with mode 1 the order's
    /// country (a call) has its diplomacy's count at +0x1F0 compared with 0.
    /// </summary>
    [Signature] public const string BlockingOrder =
        "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 83 B9 A4 00 00 00 00 8B FA 74 04 85 D2 74 57";
}
