using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the naval supply connection (NavalSupplyAdj): the decision and the six game functions it asks ----

    /// <summary>
    /// CSupplySystem's check whether a supply connection may run from a province (rcx) to another (rdx) across an
    /// adjacency for a context (r8): the goal compared with null and its naval value with 0 (cmp qword [rdx+d],0),
    /// then the source's. The function opens the log scope "adjacency.tick" for every ask.
    /// </summary>
    [Signature] public const string NavalSupplyAdj =
        "48 89 5C 24 08 48 89 6C 24 18 48 89 74 24 20 57 41 54 41 55 41 56 41 57 48 83 EC 40 49 8B E8 48 8B F2 4C 8B F9 48 85 D2 74 6F 48 83 BA ?? 00 00 00 00 7E 65 48 85 C9 0F 84 ?? ?? 00 00 E8";

    /// <summary>The adjacency's edge of two provinces (from, to) -> the edge or null: a look-up by the first province's id (the int at +0xC4), then the second's (at +0x4C).</summary>
    [Signature] public const string NavalAdjEdge = "48 63 81 ?? ?? 00 00 45 33 C9 85 C0 7E 2A 44 8B 5A 58 4C 8B D0";

    /// <summary>Whether an item may pass a tag (item, tag) -> byte: the item's look-up (the call), then its check by the tag (the second call).</summary>
    [Signature] public const string NavalAdjPassItem = "40 53 48 83 EC 20 45 33 C0 48 8B D9 E8 6F 07 00 00 8B D0 48 8B CB";

    /// <summary>Whether an object may pass a context (object, context) -> byte: the object's look-up (the call), then its check by the context (the second call).</summary>
    [Signature] public const string NavalAdjPassObject = "40 53 48 83 EC 20 45 33 C0 48 8B D9 E8 3F 07 00 00 8B D0 48 8B CB";

    /// <summary>A sea zone's check against a tag (zone, tag) -> int: the zone's list (at +0x40 and +0x4C) gone through.</summary>
    [Signature] public const string NavalAdjSeaZone = "40 53 56 57 41 57 48 83 EC 28 48 8B 71 40 45 33 FF 48 63 41 4C 41 8B FF";

    /// <summary>A sea zone's check against a tag for an item (zone, tag, item) -> byte.</summary>
    [Signature] public const string NavalAdjSeaItem = "48 89 5C 24 20 56 48 83 EC 20 48 89 6C 24 38 48 8B F1 49 8B E8 48 89 7C";

    /// <summary>A rule's check for a context (context, rule, flag) -> byte: the rule's byte at 0 read first.</summary>
    [Signature] public const string NavalAdjRule = "48 89 5C 24 10 57 48 83 EC 20 8B 01 41 0F B6 D8 89 44 24 30 48 8B FA 85";
}
