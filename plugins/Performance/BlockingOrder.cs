using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Whether a unit's list of orders blocks something: an order of the kind 0x380A does, unless the mode asks for the
/// one check the game makes then: while the order's country's diplomacy keeps a count above 0, that order does not
/// block. The game looks the country up through a call per order; here the tag table and the country array are read
/// directly.
/// </summary>
internal sealed unsafe class BlockingOrder
{
    [Function(CallingConventions.Microsoft)] internal delegate byte HasFn(nint unit, int mode);

    private const int Orders = 0x20, Count = 0x2C, Field = 0xA4, Kind = 8, Tag = 0x14, Diplomacy = 0xF88, Kept = 0x1F0;
    private static JitLayout _game = null!;
    private IHook<HasFn>? _hook;

    /// <summary>Installs the leaf; without the game's layout it stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the blocking order", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the blocking order", () => _hook = Patches.Hook<HasFn>(Sig.Find(Signatures.BlockingOrder), (unit, mode) => Has(unit, mode, *(nint*)_game.GameState, _game.TagToIndex, _game.Countries)));
    }

    /// <summary>
    /// Whether one of the unit's orders is of the kind 0x380A: that says yes at once unless the mode is 1, in which
    /// case only when the order's country's diplomacy keeps a count (at +0x1F0) of 0 or less.
    /// </summary>
    internal static byte Has(nint unit, int mode, nint state, int tagToIndex, int countries)
    {
        if (*(int*)(unit + Field) != 0 && mode == 0) return 1;
        var n = *(int*)(unit + Count);
        if (n <= 0) return 0;
        var orders = (nint*)(*(nint*)(unit + Orders));
        var table = (uint*)(*(nint*)(state + tagToIndex));
        var array = (nint*)(*(nint*)(state + countries));
        for (var i = 0; i < n; i++)
        {
            var order = orders[i];
            if (*(uint*)(order + Kind) != 0x380A) continue;
            if (mode != 1) return 1;
            var country = array[(int)table[*(uint*)(order + Tag)]];
            if (country == 0) continue;
            if (*(int*)(*(nint*)(country + Diplomacy) + Kept) <= 0) return 1;
        }
        return 0;
    }
}
