using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Whether a state's owner is the one a list of controllers was made for, and whether two raw tags name one country.
/// The game's match binary-searches the sorted (key, tag) pairs for the owner's tag, falls back to the holder's own
/// tag, then calls the sameness; the sameness checks the game state twice around a debug break. Here both read the
/// game state's tag table directly.
/// </summary>
internal sealed unsafe class ControllerMatch
{
    [Function(CallingConventions.Microsoft)] internal delegate byte MatchFn(nint holder, nint state);
    [Function(CallingConventions.Microsoft)] internal delegate byte SameFn(nint tag, int other);

    private const int Own = 0x18, Pairs = 0x3E0, Count = 0x3EC, Owner = 0xD8;
    private static JitLayout _game = null!;
    private IHook<SameFn>? _same;
    private IHook<MatchFn>? _match;

    /// <summary>Installs the two leaves, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the controller match", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the tags' sameness", () => _same = Patches.Hook<SameFn>(Sig.Find(Signatures.TagSameCountry), (tag, other) => Same(*(nint*)_game.GameState, _game.TagToIndex, *(int*)tag, other)));
        Part.Try(log, "the controller match", () => _match = Patches.Hook<MatchFn>(Sig.Find(Signatures.StateControllerMatch), (holder, state) => Matches(holder, state, *(nint*)_game.GameState, _game.TagToIndex)));
    }

    /// <summary>
    /// Whether the state's owner (the tag at +0xD8) is the holder's controller: the first pair at +0x3E0 whose key is
    /// not below it names the candidate tag (the holder's own tag at +0x18 when there is none or its key is above);
    /// that tag equal to the holder's, or of one country with it, says yes.
    /// </summary>
    internal static byte Matches(nint holder, nint state, nint gameState, int tagToIndex)
    {
        if (holder == 0 || state == 0) return 0;
        var target = *(int*)(state + Owner);
        long n = *(int*)(holder + Count);
        var cur = (byte*)*(nint*)(holder + Pairs);
        if (n <= 0 || cur == null)
        {
            n = 0;
            cur = null;
        }
        var end = cur + n * 8;
        while (n > 0)
        {
            var half = n >> 1;
            var step = half + (n & 1);
            if (*(int*)(cur + half * 8) < target) cur += step * 8;
            n = half;
        }
        var a = cur != end && target >= *(int*)cur ? *(int*)(cur + 4) : *(int*)(holder + Own);
        var b = *(int*)(holder + Own);
        if (a == b) return 1;
        return a == 0 || b == 0 ? (byte)0 : Same(gameState, tagToIndex, a, b);
    }

    /// <summary>Whether two raw tags have the same index in the game state's table; never when there is no game state.</summary>
    internal static byte Same(nint gameState, int tagToIndex, int a, int b)
    {
        if (gameState == 0) return 0;
        var table = (uint*)(*(nint*)(gameState + tagToIndex));
        return table[a] == table[b] ? (byte)1 : (byte)0;
    }
}
