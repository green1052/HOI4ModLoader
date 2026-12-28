using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A country's non-local routes: while they are worked out, the thread's memo (<see cref="Memo"/>) stands in for
/// the game's, so the map is asked only for a province it has not answered yet. The memo makes room for the game's
/// provinces when they are more than the least it holds and at most the most.
/// </summary>
internal sealed unsafe partial class SupplyMemo
{
    [Function(CallingConventions.Microsoft)] private delegate void RoutesFn(byte* countrySupply, byte* system, byte* context, nint supplies);

    /// <summary>Where the game state keeps its number of provinces.</summary>
    private const int ProvinceCount = 0x2BC;
    private static IHook<RoutesFn>? _routes;

    /// <summary>Hooks the function that works out a country's non-local routes: the memo is opened around each call.</summary>
    internal void OpenRoutes(Logger log) =>
        Part.Try(log, "the non-local routes' scope", () =>
        {
            if (_game == null) throw new InvalidOperationException("the game's layout is not known");
            _routes = Patches.Hook<RoutesFn>(Sig.Find(Signatures.SupplyNonLocalRoutes), Routes);
            _routes.Activate();
        });

    /// <summary>The provinces the memo makes room for: the game's own when they are more than the least and at most the most, else the least.</summary>
    internal static uint RoutesCapacity(int provinces) => provinces is > Memo.Least and <= Memo.Most ? (uint)provinces : Memo.Least;

    private static void Routes(byte* countrySupply, byte* system, byte* context, nint supplies)
    {
        var game = _game != null && _game.GameState != 0 ? *(byte**)_game.GameState : null;
        var provinces = game == null ? 0 : *(int*)(game + ProvinceCount);
        Memo.Thread ??= new Memo();
        Memo.Thread.Enter(RoutesCapacity(provinces));
        try { _routes!.OriginalFunction(countrySupply, system, context, supplies); }
        finally { Memo.Thread.Leave(); }
    }
}
