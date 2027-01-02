using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- whether a unit type is one of a list (SubUnitMatch) ----

    /// <summary>
    /// CSubUnit::MatchesList(sub unit, list) -> whether the unit type (its id at +8, its archetype's at the archetype's
    /// +8, and that archetype's parent's) is among the list's entries (at +0, their count at +0x0C), else whether one
    /// of their categories meets the type's: the game compares every entry with each of the three one by one and asks
    /// for the type's categories (the second call) again for every entry.
    /// </summary>
    [Signature] public const string SubUnitMatchesList =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48 63 5A 0C 45 33 C0";
}
