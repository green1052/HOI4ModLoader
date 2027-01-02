using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the country slot's clear (CountrySlotClear) ----

    /// <summary>
    /// ClearCountrySlot(self, tag) -> void: the tag's index (0 for the tag 0, else a call to the tag manager's lookup),
    /// the slot at +0x30 by it, and its 8 bytes at +0xF0 set to 0 when there is a slot. Matched several times by the
    /// first half alone; the store of 0F0h picks this one. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string CountrySlotClear =
        "40 53 48 83 EC 20 83 3A 00 48 8B D9 75 04 33 C0 EB 08 48 8B CA E8 ?? ?? ?? ?? 48 63 C8 48 8B 43 30 48 8B 14 C8 48 85 D2 74 0B 48 C7 82 F0 00 00 00 00 00 00 00";
}
