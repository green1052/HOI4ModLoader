using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the scan for a relation state (RelationStateScan) ----

    /// <summary>
    /// IsAnyCountryWithRelationState2(unused, country) -> whether any has: the country's diplomacy (its +0x11F8) kept,
    /// then two debug checks, then every country (the tag manager's array at +0x310) asked for its index through a call
    /// and its relation (the diplomacy's +0x788 by the index) compared with the state 2 at +8. The match is the
    /// function's first bytes.
    /// </summary>
    [Signature] public const string RelationStateScan =
        "48 89 5C 24 08 48 89 6C 24 18 48 89 74 24 20 57 48 83 EC 30 80 3D ?? ?? ?? ?? 00 48 8B F2 48 8B AA F8 11 00 00";
}
