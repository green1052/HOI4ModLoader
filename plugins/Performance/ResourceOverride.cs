using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A building's override of a resource's value, and the country's resources worked out from its buildings. The game
/// copies every entry's pairs to an array on the heap before it looks one up, and asks the game for each building's
/// active flag and for each pair's override; here the pairs are read where they are and the sums are done in one pass.
/// </summary>
internal sealed unsafe class ResourceOverride
{
    [Function(CallingConventions.Microsoft)] internal delegate nint LookupFn(nint list, nint result, int building, int resource);
    [Function(CallingConventions.Microsoft)] internal delegate void CalcFn(nint self, nint tag, nint resources);

    private static JitLayout _game = null!;
    private IHook<LookupFn>? _lookup;
    private IHook<CalcFn>? _calc;

    /// <summary>Installs the two hooks, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the resource override", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the resource override's lookup", () => _lookup = Patches.Hook<LookupFn>(Sig.Find(Signatures.ResourceOverrideLookup), (list, result, building, resource) =>
        {
            *(long*)result = Lookup(list, building, resource);
            return result;
        }));
        Part.Try(log, "the country's resources", () => _calc = Patches.Hook<CalcFn>(Sig.Find(Signatures.CountryResourceCalc), (self, tag, resources) => Calc(self, tag, resources, *(nint*)_game.GameState, _game.TagToIndex, _game.Countries)));
    }

    /// <summary>
    /// The resource's value under the building in the list: the entries of 0x20 bytes (at +0x7A0, the count at +0x7AC)
    /// are read for the building's id at +0, and an entry's 16-byte (resource id, value) pairs (at +8, the count at
    /// +0x14) for the resource's id; an entry without pairs is passed over. 0 when there is none.
    /// </summary>
    internal static long Lookup(nint list, int building, int resource)
    {
        var count = *(int*)(list + 0x7AC);
        if (count <= 0) return 0;
        var end = (byte*)(*(nint*)(list + 0x7A0)) + count * 0x20L;
        for (var entry = (byte*)*(nint*)(list + 0x7A0); entry != end; entry += 0x20)
        {
            if (*(int*)entry != building) continue;
            var pairs = *(int*)(entry + 0x14);
            if (pairs <= 0) continue;
            var last = (byte*)*(nint*)(entry + 8) + pairs * 0x10L;
            for (var pair = (byte*)*(nint*)(entry + 8); pair != last; pair += 0x10)
                if (*(int*)pair == resource) return *(long*)(pair + 8);
        }
        return 0;
    }

    /// <summary>
    /// The resources of the country of the tag from the items at +0x38 (the count at +0x44): an item's level (the
    /// 16-bit at +0x42) times its definition's (at +0x1E0) values in the pairs at +0x1F8 (the count at +0x204) is
    /// added to the sums at +8 of <paramref name="resources"/>, 16 bytes per resource id. While the country's list
    /// object (at +0x11F8) names the item's id (at +8) with its flag at +0x14 set, the lookup's value under that id
    /// is added to each pair's first, and only a positive sum times the level counts (the game's product with 100000
    /// over 100000 once it could overflow).
    /// </summary>
    internal static void Calc(nint self, nint tag, nint resources, nint gameState, int tagToIndex, int countries)
    {
        var count = *(int*)(self + 0x44);
        if (count <= 0) return;
        var list = *(nint*)(LeafBypass.Country(gameState, tagToIndex, countries, tag) + 0x11F8);
        var items = (nint*)(*(nint*)(self + 0x38));
        var sums = (byte*)*(nint*)(resources + 8);
        for (var i = 0; i < count; i++)
        {
            var item = (byte*)items[i];
            var level = *(short*)(item + 0x42);
            if (level <= 0) continue;
            var definition = *(nint*)(item + 0x1E0);
            var pairs = *(int*)(definition + 0x204);
            if (pairs <= 0) continue;
            var id = *(int*)(item + 8);
            var over = Listed(list, id);
            var pair = (byte*)*(nint*)(definition + 0x1F8);
            for (var k = 0; k < pairs; k++, pair += 16)
            {
                var slot = sums + 16L * *(int*)pair;
                if (!over)
                {
                    *(long*)slot = unchecked(*(long*)slot + level * *(long*)(pair + 8));
                    continue;
                }
                var total = Lookup(list, id, *(int*)pair) + *(long*)(pair + 8);
                if (total <= 0) continue;
                var product = unchecked(level * total);
                // Past 2^45 the game's product with 100000 overflows: as the reference does, it is divided unsigned there.
                *(long*)slot = unchecked(*(long*)slot + (product <= 1L << 45 ? product : (long)((ulong)product * 100000UL / 100000UL)));
            }
        }
    }

    /// <summary>Whether the list's entries (0x20 bytes at +0x7A0, the count at +0x7AC) name the building's id with their int at +0x14 set.</summary>
    private static bool Listed(nint list, int building)
    {
        var count = *(int*)(list + 0x7AC);
        if (count <= 0) return false;
        var entry = (byte*)*(nint*)(list + 0x7A0);
        for (var i = 0; i < count; i++, entry += 0x20)
            if (*(int*)entry == building) return *(int*)(entry + 0x14) != 0;
        return false;
    }
}
