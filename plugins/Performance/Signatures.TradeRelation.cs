using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the trade relation (TradeRelation): whether two countries can trade ----

    /// <summary>
    /// CDiplomaticRelation::CanTrade(relation) -> whether trade is possible: nothing at +0x2F8, no war that has begun
    /// (the war at +0x2E8, its byte at +0x49), then the owner (the tag at +0x50) and the target (+0x1F0, its tag at
    /// +0x2D0), and nothing at +0x260 or +0x268.
    /// </summary>
    [Signature] public const string TradeRelation =
        "40 53 48 83 EC 20 48 83 B9 F8 02 00 00 00 48 8B D9 0F 85 ?? ?? ?? ?? 48 8B 81 E8 02 00 00 48 85 C0 74 06 80 78 49 00 74 75 48 83 C1 50";
}
