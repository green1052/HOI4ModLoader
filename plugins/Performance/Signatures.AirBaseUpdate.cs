using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- an air base's update (AirBaseUpdate): one leaf ----

    /// <summary>
    /// An air base's update (airbase, manager, capacity) -> void: the sums at +0xE0 and +0xE8 are cleared, the base's
    /// tag at +0xB0 names the country's data in the manager's array at +0x30 (nothing to sum without it or with its
    /// long at +0xD0 not above 0, or while the manager's object at +0x68 has its byte at +0x864 set), the capacity
    /// goes to +0xD8, and each wing group at +0xB8 (the count at +0xC4) is asked twice: for its weighted planes (the
    /// call at +0x16B) and its supply (the call at +0x182), each added to a sum.
    /// </summary>
    [Signature] public const string AirBaseUpdate =
        "48 89 5C 24 18 55 56 57 48 83 EC 30 80 3D ?? ?? ?? ?? 00 49 8B D8 48 8B F2 48 8B F9 0F 84 ?? ?? ?? ?? 80 3D ?? ?? ?? ?? 00 75 5B 8B 42 0C 39 81 AC 00 00 00 75 0B 8B 42 08 39 81 A8 00 00 00";
}
