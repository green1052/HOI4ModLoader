using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Whether two countries can trade: the game asks a diplomatic relation for several things one after the other, each
/// through a call. The same is read directly, the cheap asks first: an embargo (+0x2F8), a block (+0x260 or +0x268)
/// or a war that has begun end it with no; else the owner's trade influence on the target's country must be positive.
/// </summary>
internal sealed unsafe class TradeRelation
{
    [Function(CallingConventions.Microsoft)] internal delegate byte CanTradeFn(nint relation);

    private const int Owner = 0x50, Target = 0x1F0, Block = 0x260, Block2 = 0x268, War = 0x2E8, Embargo = 0x2F8, Influences = 0xF0, InfluenceCount = 0xFC, TargetTag = 0x2D0;

    private static JitLayout _game = null!;
    private IHook<CanTradeFn>? _hook;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the trade relation", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the trade relation", () => _hook = Patches.Hook<CanTradeFn>(Sig.Find(Signatures.TradeRelation), relation => Allows(relation, *(nint*)_game.GameState, _game.TagToIndex, _game.Countries)));
    }

    /// <summary>
    /// Whether the relation at <paramref name="relation"/> allows trade between its owner and its target: no under an
    /// embargo, a block or a war that has begun; else whether the owner's influence on the target's country (the
    /// array at +0xF0 of the owner's country, by the target's index) is positive.
    /// </summary>
    internal static byte Allows(nint relation, nint state, int tagToIndex, int countries)
    {
        if (*(long*)(relation + Embargo) != 0 || *(long*)(relation + Block) != 0 || *(long*)(relation + Block2) != 0) return 0;
        var war = *(nint*)(relation + War);
        if (war != 0 && *(byte*)(war + 0x49) == 0) return 0;

        var tags = (uint*)(*(nint*)(state + tagToIndex));
        var list = (nint*)(*(nint*)(state + countries));
        var ownerTag = *(uint*)(relation + Owner);
        var owner = list[ownerTag == 0 ? 0 : tags[ownerTag]];
        if (*(int*)(owner + InfluenceCount) == 0) return 0;

        var targetTag = *(uint*)(*(nint*)(*(nint*)(relation + Target) + TargetTag) + 8);
        return *(long*)(*(nint*)(owner + Influences) + (targetTag == 0 ? 0 : tags[targetTag]) * 8L) > 0 ? (byte)1 : (byte)0;
    }
}
