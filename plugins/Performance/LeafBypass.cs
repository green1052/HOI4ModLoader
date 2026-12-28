using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Four leaves the game asks for all the time, each wrapped in a debug check: a tag's index, the country of a tag
/// (the game has two of these), a country's cached trade influence and a province's entry in a supply system's sparse
/// map. Here each reads what it is asked for at once. A tag without a game state keeps its own number, and a province
/// without an entry goes to the game's insertion. The war test of the same kind (<c>CCountry::IsAtWarWith</c>) is
/// named by the overlords' chains on master, so it is left to the game.
/// </summary>
internal sealed unsafe class LeafBypass
{
    [Function(CallingConventions.Microsoft)] internal delegate uint IndexFn(nint tag);
    [Function(CallingConventions.Microsoft)] internal delegate nint CountryFn(nint tag);
    [Function(CallingConventions.Microsoft)] internal delegate nint InfluenceFn(nint country, nint result, nint tag);
    [Function(CallingConventions.Microsoft)] internal delegate nint SparseFn(nint map, int province);

    private const int InfluenceCount = 0xFC, InfluenceEntries = 0xF0, EntrySize = 0xD8;

    private static JitLayout _game = null!;
    private IHook<IndexFn>? _index;
    private IHook<CountryFn>? _country, _countryTwin;
    private IHook<InfluenceFn>? _influence;
    private IHook<SparseFn>? _sparse;

    /// <summary>Installs the five hooks, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the leaves", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the tag index leaf", () => _index = Patches.Hook<IndexFn>(Sig.Find(Signatures.LeafTagIndex), tag => Index(*(nint*)_game.GameState, _game.TagToIndex, tag)));
        Part.Try(log, "the country of a tag leaves", () =>
        {
            // The main lookup is found by its end; its twin (the same checks, another debug message) by its start.
            _country = Patches.Hook<CountryFn>(Sig.Function(Sig.Find(Signatures.CountryOfTag)).Begin, tag => Country(*(nint*)_game.GameState, _game.TagToIndex, _game.Countries, tag));
            _countryTwin = Patches.Hook<CountryFn>(Sig.Find(Signatures.LeafCountryOfTagTwin), tag => Country(*(nint*)_game.GameState, _game.TagToIndex, _game.Countries, tag));
        });
        Part.Try(log, "the trade influence leaf", () => _influence = Patches.Hook<InfluenceFn>(Sig.Find(Signatures.LeafTradeInfluence), Influence));
        Part.Try(log, "the sparse map's lookup leaf", () =>
        {
            IHook<SparseFn>? hook = null;
            hook = Patches.Hook<SparseFn>(Sig.Find(Signatures.LeafSparseLookup), (map, province) =>
            {
                var entry = Sparse(map, province);
                return entry != 0 ? entry : hook!.OriginalFunction(map, province);
            });
            _sparse = hook;
        });
    }

    /// <summary>A tag's index in the game state's table; the tag itself when there is no game state.</summary>
    internal static uint Index(nint state, int tagToIndex, nint tag)
    {
        var raw = *(int*)tag;
        return state == 0 ? (uint)raw : *(uint*)(*(nint*)(state + tagToIndex) + 4L * raw);
    }

    /// <summary>The country of a tag: the first country for the tag 0, else the country array's entry of the tag's index.</summary>
    internal static nint Country(nint state, int tagToIndex, int countries, nint tag)
    {
        var raw = *(int*)tag;
        var index = raw == 0 ? 0 : *(uint*)(*(nint*)(state + tagToIndex) + 4L * raw);
        return *(nint*)((byte*)*(nint*)(state + countries) + 8L * (int)index);
    }

    /// <summary>A country's cached trade influence (an entry per country index) on the country of a tag, whose index is at +4; nothing when none is cached.</summary>
    internal static nint Influence(nint country, nint result, nint tag)
    {
        if (*(int*)(country + InfluenceCount) == 0)
        {
            *(nint*)result = 0;
            return result;
        }
        *(nint*)result = *(nint*)((byte*)*(nint*)(country + InfluenceEntries) + 8L * *(int*)(tag + 4));
        return result;
    }

    /// <summary>The address of a province's entry in a sparse map (its index map at +0, its entries at +0x18, 0xD8 bytes each); 0 when the province has none yet.</summary>
    internal static nint Sparse(nint map, int province)
    {
        var slot = *(int*)(*(nint*)map + 4L * province);
        return slot >= 0 ? (nint)((byte*)*(nint*)(map + 0x18) + EntrySize * (long)slot) : 0;
    }
}
