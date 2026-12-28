using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Whether one of a state's building items counts as an active resource: an item whose level is above 0 whose building
/// has its flag set, or whose id is on the owner country's resource list with a flag. The game looks the country up
/// and asks the list through calls; here both are read directly.
/// </summary>
internal sealed unsafe class ActiveResource
{
    [Function(CallingConventions.Microsoft)] internal delegate byte HasFn(nint self);

    private static JitLayout _game = null!;
    private IHook<HasFn>? _hook;

    /// <summary>Installs the leaf; without the game's layout it stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the active resource", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the active resource", () => _hook = Patches.Hook<HasFn>(Sig.Find(Signatures.ActiveResource), self => Has(self, *(nint*)_game.GameState, _game.TagToIndex, _game.Countries)));
    }

    /// <summary>
    /// Whether one of the items at +0x170 (the count at +0x17C) is active: its level (the 16-bit value at +0x42) must be
    /// above 0, and either its building (at +0x1E0) has the int at +0x204 set, or its id (at +8) is on the country of the
    /// owner tag (at +0xCC) in its list object at +0x11F8 (entries of 0x20 bytes at +0x7A0, the count at +0x7AC) with
    /// the entry's int at +0x14 set.
    /// </summary>
    internal static byte Has(nint self, nint gameState, int tagToIndex, int countries)
    {
        var items = (nint*)(*(nint*)(self + 0x170));
        nint list = 0;
        var loaded = false;
        for (int i = 0, n = *(int*)(self + 0x17C); i < n; i++)
        {
            var item = (byte*)items[i];
            if (*(short*)(item + 0x42) <= 0) continue;
            if (*(int*)(*(nint*)(item + 0x1E0) + 0x204) != 0) return 1;
            if (!loaded)
            {
                list = *(nint*)(LeafBypass.Country(gameState, tagToIndex, countries, self + 0xCC) + 0x11F8);
                loaded = true;
            }
            if (Listed(list, item + 8)) return 1;
        }
        return 0;
    }

    /// <summary>Whether the list's entries of 0x20 bytes (at +0x7A0, the count at +0x7AC) hold the key at +0 with the int at +0x14 set.</summary>
    private static bool Listed(nint list, byte* key)
    {
        var entry = (byte*)*(nint*)(list + 0x7A0);
        var wanted = *(int*)key;
        for (int k = 0, n = *(int*)(list + 0x7AC); k < n; k++, entry += 0x20)
            if (*(int*)entry == wanted) return *(int*)(entry + 0x14) != 0;
        return false;
    }
}
