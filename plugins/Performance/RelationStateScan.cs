using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Whether any country has the relation state 2 with a country: the game goes through every country, skips the one
/// asked about, asks the tag manager for each country's index through a call and looks the relation up by it in the
/// country's diplomacy (the array at +0x788 of its +0x11F8). Here the index is read from the game state's tag table
/// directly (the tag 0 the index 0), the countries from the game state's array, as the compiled triggers' layout
/// knows them.
/// </summary>
internal sealed unsafe class RelationStateScan
{
    [Function(CallingConventions.Microsoft)] internal delegate byte AnyFn(nint unused, nint country);

    private const int Diplomacy = 0x11F8, Relations = 0x788, Tag = 8, State = 8;
    private static JitLayout _game = null!;
    private IHook<AnyFn>? _any;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the relation states", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the scan for a relation state", () => _any = Patches.Hook<AnyFn>(Sig.Find(Signatures.RelationStateScan), (_, country) => Any((byte*)country, *(nint*)(*(nint*)_game.GameState + _game.Countries), *(nint*)(*(nint*)_game.GameState + _game.TagToIndex))));
    }

    /// <summary>Whether any country but <paramref name="country"/> has the relation state 2 with it.</summary>
    internal static byte Any(byte* country, nint countriesArray, nint tagToIndex)
    {
        var diplomacy = *(byte**)(country + Diplomacy);
        var countries = *(byte***)(countriesArray);
        var count = *(int*)(countriesArray + 0x0C);
        if (count <= 0) return 0;
        var indices = (int*)tagToIndex;
        var relations = *(byte***)(diplomacy + Relations);
        for (var i = 0; i < count; i++)
        {
            var other = countries[i];
            if (other == country) continue;
            var raw = *(uint*)(other + Tag);
            var index = raw != 0 ? indices[raw] : 0;
            var relation = relations[index];
            if (relation != null && relation[State] == 2) return 1;
        }
        return 0;
    }
}
