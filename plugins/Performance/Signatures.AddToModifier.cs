using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a dynamic modifier's entries added to a modifier (AddToModifier): the function and what it calls ----

    /// <summary>
    /// CDynamicModifierContainer::AddToModifier(container, destination): for each 64-byte entry, under a scope bound
    /// to the entry's target, asks its trigger, adds the entry's fixed part to the destination's modifier (+0x10) and
    /// evaluates its values into the entry's cache; a localisation breakdown is made for an entry whose values are
    /// not all zero. No entries (+0x34) ends it at once.
    /// </summary>
    [Signature] public const string AddToModifier =
        "48 89 54 24 10 48 89 4C 24 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 68 FE FF FF 48 81 EC 98 02 00 00 4C 8B F2 48 8B F9 45 33 E4 44 88 61 40 44 39 61 34";

    /// <summary>A scope's constructor (scope) -> scope: an empty scope of 0xC0 bytes whose parent (at +0x18) is itself.</summary>
    [Signature] public const string ScopeConstructor =
        "33 D2 48 8D 05 ?? ?? ?? ?? 48 89 01 89 51 08 C7 41 0C 01 00 00 00 C7 41 10 9E BA A6 5E 48 89 49 18 48 89 49 20 48 89 49 28 48 89 51 30 48 89 51 38 48 89 51 40 48 89 51 48";

    /// <summary>A scope's destructor (scope): releases what it holds (the objects at +0x30, +0x38 and +0x40 first).</summary>
    [Signature] public const string ScopeDestructor =
        "40 53 48 83 EC 20 48 8D 05 ?? ?? ?? ?? 48 8B D9 48 89 01 48 8B 49 30 48 85 C9 74 0A 48 8B 01 BA 01 00 00 00 FF 10 48 8B 4B 38";

    /// <summary>A scope is given a country (scope, tag, flag): the tag's number goes to +8.</summary>
    [Signature] public const string ScopeSetCountry =
        "48 89 5C 24 08 57 48 83 EC 20 48 8B FA 48 8B D9 45 84 C0 74 15 E8 ?? ?? ?? ?? 8B 07 89 43 08 48 8B 5C 24 30 48 83 C4 20 5F C3";

    /// <summary>A scope is given an object (scope, object, flag).</summary>
    [Signature] public const string ScopeSetObject =
        "48 89 5C 24 08 57 48 83 EC 30 48 8B FA 48 8B D9 45 84 C0 74 05 E8 ?? ?? ?? ?? 80 3D ?? ?? ?? ?? 00 74 5A 80 3D ?? ?? ?? ?? 00 75 51 48 8B CF E8";

    /// <summary>A scope is given an int (scope, value, flag): the value goes to +0xA8.</summary>
    [Signature] public const string ScopeSetInt =
        "48 89 5C 24 08 57 48 83 EC 20 8B FA 48 8B D9 45 84 C0 74 16 E8 ?? ?? ?? ?? 89 BB A8 00 00 00 48 8B 5C 24 30 48 83 C4 20 5F C3 48 8B 5C 24 30 89 B9 A8 00 00 00 48 83 C4 20 5F C3";

    /// <summary>A scope is given two ints (scope, both as one qword, flag): they go to +0x90.</summary>
    [Signature] public const string ScopeSetPair =
        "48 89 5C 24 08 57 48 83 EC 20 48 8B DA 48 8B F9 45 84 C0 74 17 E8 ?? ?? ?? ?? 48 89 9F 90 00 00 00 48 8B 5C 24 30 48 83 C4 20 5F C3 48 89 99 90";

    /// <summary>Whether a modifier holds nothing: its +0x78, +0x24 and 16-byte entries are looked at.</summary>
    [Signature] public const string ModifierIsEmpty =
        "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 83 79 78 00 7F 6D 83 79 24 00 75 67 48 8B 19 48 63 71 0C 48 C1 E6 04 48 03 F3 48 3B DE 74 42";

    /// <summary>CModifier::AddModifier(modifier, source wrapper, scale, scope mask, name) -> modifier: the source's entries are merged in.</summary>
    [Signature] public const string ModifierAddModifier =
        "48 89 5C 24 20 55 41 56 41 57 48 83 EC 30 83 BA 88 00 00 00 00 45 8B F9 49 8B D8 4C 8B F2 48 8B E9 75 10 83 7A 34 00 75 0A 83 7A 1C 00";

    /// <summary>
    /// CModifier::AddSingle(modifier, pair, scale): one (id, value) pair (16 bytes) is added, unless the modifier's
    /// mask at +0xA8 leaves none of the modifier definition's flags (the database, then +0x64).
    /// </summary>
    [Signature] public const string ModifierAddSingle =
        "48 89 5C 24 18 41 56 48 83 EC 40 4C 63 0A 49 8B D8 48 8B 05 ?? ?? ?? ?? 4C 8B F2 4D 6B C1 78 4C 8B D9 45 8B 44 00 64 44 85 81 A8 00 00 00 0F 84";
}
