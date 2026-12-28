using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a modifier's value (ModifierShadow): the lookup, what changes a modifier, and the country's working-out ----

    /// <summary>
    /// CModifier::GetValue(modifier, out, id) -> out: a lower bound over the modifier's entries (16 bytes each: an id,
    /// then a value) by id. A found entry is 0 when its definition (the database behind a slot, 0x78 bytes each)
    /// needs a DLC the owned mask (a function behind a slot) has not, and kept to 0..100000 when the definition's
    /// flags at +0x60 say so (bit 4). Not found: 0. The match is the function's first bytes up to the empty check.
    /// </summary>
    [Signature] public const string ModifierGetValue =
        "48 89 5C 24 18 48 89 74 24 20 57 48 83 EC 20 4C 63 49 0C 33 FF 48 8B 31 4D 8B D1 49 C1 E2 04 48 8B DA 4C 03 D6 4D 85 C9 7E 32";

    /// <summary>
    /// CCountry::CalcModifier(country): the country's modifier is asked for a value, then cleared and filled again,
    /// under the profile name "country.calc_modifier". The match is the function's first bytes.
    /// </summary>
    [Signature] public const string CountryCalcModifier =
        "48 89 4C 24 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 78 FF FF FF 48 81 EC 88 01 00 00 4C 8B F1";

    /// <summary>CModifier::Clear(modifier): its size 0 and its two lists of flags cleared; the entries' buffer stays.</summary>
    [Signature] public const string ModifierClear =
        "48 89 5C 24 08 57 48 83 EC 20 33 D2 48 8B D9 E8 ?? ?? ?? ?? 48 8B 7B 70 C7 43 0C 00 00 00 00";

    /// <summary>CModifier::~CModifier(modifier): its entries' buffer is freed through the allocator at +0x10 and its lists are let go of.</summary>
    [Signature] public const string ModifierDestructor =
        "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B D9 B2 01 E8 ?? ?? ?? ?? 33 F6 89 73 0C 48 8B 8B 90 00 00 00";

    /// <summary>
    /// CModifier::CopyScaled(destination, source, depth, keep the depth, a positive and a negative scale): the source's
    /// entries, scaled, go into the destination. What a modifier's breakdowns are made with.
    /// </summary>
    [Signature] public const string ModifierCopyScaled =
        "48 89 5C 24 10 44 88 4C 24 20 44 89 44 24 18 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 50 8B 42 0C 4C 8B E1 B9 04 00 00 00 45 0F B6 F9";
}
