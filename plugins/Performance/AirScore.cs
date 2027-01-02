using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A country's air score: the game asks each air base for the country's slot and each wing for its stat through calls
/// wrapped in debug checks; here the slot is looked up by the tag's index and the stat read from the wing's mission
/// table (or its own row) directly, with the products summed as the game sums them. A tooltip is left to the game.
/// </summary>
internal sealed unsafe class AirScore
{
    [Function(CallingConventions.Microsoft)] internal delegate nint ScoreFn(nint country, nint result, nint tooltip);

    private static JitLayout _game = null!;
    private static long* _multiplier = null!;
    private static delegate* unmanaged<nint, nint> _airData;
    private IHook<ScoreFn>? _hook;

    /// <summary>Installs the leaf; without the game's layout it stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the air score", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the country's air score", () =>
        {
            var at = Sig.Find(Signatures.CountryAirScore);
            var image = Image.Game;
            var code = (byte*)at;
            var whole = (int)(Sig.Function(at).End - at);
            // The country's air data is asked through the function's first two calls, which go to the same function.
            nint Call(int at) => (nint)(code + at + 5 + *(int*)(code + at + 1));
            var air = Call(0x35);
            if (code[0x35] != 0xE8 || code[0x4D] != 0xE8 || Call(0x4D) != air || !image.InCode(air, 1))
                throw new InvalidOperationException("the air score does not ask the country's air data twice");
            long* multiplier = null;
            for (var i = 0; i + 8 <= whole; i++)
                if (code[i] == 0x48 && code[i + 1] == 0x0F && code[i + 2] == 0xAF && code[i + 3] == 0x1D)
                {
                    var slot = code + i + 8 + *(int*)(code + i + 4);
                    if (image.InData((nint)slot, 8)) { multiplier = (long*)slot; break; }
                }
            if (multiplier == null) throw new InvalidOperationException("the air score does not show its multiplier");
            _airData = (delegate* unmanaged<nint, nint>)air;
            _multiplier = multiplier;
            IHook<ScoreFn>? hook = null;
            hook = Patches.Hook<ScoreFn>(at, (country, result, tooltip) =>
            {
                if (tooltip != 0) return hook!.OriginalFunction(country, result, tooltip);
                *(long*)result = Score(country, *(nint*)_game.GameState, _game.TagToIndex, _airData, _multiplier);
                return result;
            });
            _hook = hook;
        });
    }

    /// <summary>
    /// The score: nothing without the country's air data (at <paramref name="airData"/>); else the sum over its bases
    /// (at +0x10, the count at +0x1C) of every wing's term, for the bases whose slot for the country's tag (at +8)
    /// exists: the tag's index against the base's count at +0x3C, its slot in the array at +0x30, the groups at
    /// +0xB8 of the slot (the count at +0xC) and the wings of each group (at +0x28, the count at +0x34). The sum
    /// times the multiplier over 100000.
    /// </summary>
    internal static long Score(nint country, nint gameState, int tagToIndex, delegate* unmanaged<nint, nint> airData, long* multiplier)
    {
        var air = airData(country);
        if (air == 0) return 0;
        var index = LeafBypass.Index(gameState, tagToIndex, country + 8);
        long total = 0;
        var bases = (byte**)(*(nint*)(air + 0x10));
        for (var b = 0; b < *(int*)(air + 0x1C); b++)
        {
            var airBase = bases[b];
            if (index >= (uint)*(int*)(airBase + 0x3C)) continue;
            var slot = *(nint*)(*(nint*)(airBase + 0x30) + 8L * index);
            if (slot == 0) continue;
            var groups = (byte**)(*(nint*)(slot + 0xB8));
            for (var g = 0; g < *(int*)(slot + 0xB8 + 0xC); g++)
            {
                var group = groups[g];
                var wings = (byte**)(*(nint*)(group + 0x28));
                for (var w = 0; w < *(int*)(group + 0x34); w++)
                {
                    var wing = wings[w];
                    total = unchecked(total + Term(Stat(wing), *(int*)(wing + 0x7C)));
                }
            }
        }
        return unchecked(total * *multiplier) / 100000L;
    }

    /// <summary>
    /// A wing's stat 0x33: the row of its mission table (at +0x970) that the byte at +0x18 names (rows of 0x278 bytes,
    /// the stats 8 bytes apart) while the byte is not -1; else the wing's own row at +0x390.
    /// </summary>
    private static long Stat(byte* wing)
    {
        var mission = *(sbyte*)(wing + 0x970 + 0x18);
        return mission != -1 ? *(long*)(*(nint*)(wing + 0x970) + mission * 0x278L + 0x33 * 8) : *(long*)(wing + 0x390 + 0x33 * 8);
    }

    /// <summary>
    /// A wing's share of the score: its planes times its stat, as the game's product of the planes with 100000, the
    /// stat, and the division by 100000 gives it while nothing overflows (a stat within 90000000 and planes within a
    /// million); beyond that the game's expression, with its wrapping, is taken.
    /// </summary>
    internal static long Term(long stat, int planes)
    {
        if (unchecked((ulong)stat + 90000000UL) <= 180000000UL && unchecked((ulong)planes + 1000000UL) <= 2000000UL) return unchecked(planes * stat);
        var scaled = unchecked(planes * 100000L);
        return unchecked(scaled * stat) / 100000L;
    }
}
