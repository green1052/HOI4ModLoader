using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the active resource (ActiveResource): one leaf of the states ----

    /// <summary>
    /// CState::HasActiveResourceItem(state) -> whether: the items at +0x170 (the count at +0x17C) are walked, each one's
    /// building at +0x1E0 compared at +0x204, then the owner's country (a call) asked through its list at +0x11F8 for
    /// the item's id at +8, then the item's level at +0x42 compared with 0.
    /// </summary>
    [Signature] public const string ActiveResource =
        "39 B1 7C 01 00 00 7E 5C 8B DE 48 8B 87 70 01 00 00 48 8B 2C 03 48 8B 85 E0 01 00 00 83 B8 04 02 00 00 00 75 1F 48 8D 8F CC 00 00 00 E8";
}
