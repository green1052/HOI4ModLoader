using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A supply leaf scales a value: the falling series of -100000 comes off the item's quadword (+8), the rest is scaled
/// by the item's index (+0) into a table of 32-byte entries (the object's +0x10) by a thousandth, the series goes
/// back on and nothing below 0 remains. The game works the series out on every call; here it is remembered on the
/// thread that asks while its three constants stand.
/// </summary>
internal sealed unsafe class GaussMulLeaf
{
    [Function(CallingConventions.Microsoft)] internal delegate nint MulFn(nint self, nint result, nint unused, nint item);

    private IHook<MulFn>? _mul;
    private nint _floor, _rate;
    private long* _step;

    internal void Install(Logger log)
    {
        Part.Try(log, "the supply leaf's scaling", () =>
        {
            var (floor, step, rate) = SupplyMath.SeriesGlobals(Sig.Find(Signatures.SupplySeries));
            _floor = floor;
            _step = (long*)step;
            _rate = rate;
            _mul = Patches.Hook<MulFn>(Sig.Find(Signatures.GaussMulLeaf), OnMul);
        });
    }

    private nint OnMul(nint self, nint result, nint unused, nint item)
    {
        *(long*)result = Scale((byte*)self, (byte*)item, *(long*)_floor, *_step, *(long*)_rate);
        return result;
    }

    [ThreadStatic] private static (long Floor, long Step, long Rate, long Series, bool Kept) t_cache;

    /// <summary>The scaled value of <paramref name="item"/>: the series of -100000 remembered on the thread while the three constants stand.</summary>
    internal static long Scale(byte* self, byte* item, long floor, long step, long rate)
    {
        var cache = t_cache;
        long series;
        if (cache.Kept && cache.Floor == floor && cache.Step == step && cache.Rate == rate) series = cache.Series;
        else
        {
            series = SupplyMath.Series(-100000, floor, step, rate);
            t_cache = (floor, step, rate, series, true);
        }
        return Scale(item, series, *(long*)(*(nint*)(self + 0x10) + 32L * *(int*)item));
    }

    /// <summary>The value as the game gives it from the series, the scale and the item.</summary>
    internal static long Scale(byte* item, long series, long scale)
    {
        var result = unchecked((*(long*)(item + 8) - series) * scale) / 100000 + series;
        return result > 0 ? result : 0;
    }
}
