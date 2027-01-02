using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A country's strength ratio: its current strength (at +0x38) over its maximum (at +0x150), in 100000ths and at
/// most 100000, with nothing when the maximum is not above 0. The game's leaf, which has no unwind information,
/// is replaced by the same arithmetic without its stores to its result along the way; the pointer it is given
/// comes back as it does.
/// </summary>
internal sealed unsafe class StrengthRatio
{
    [Function(CallingConventions.Microsoft)] internal delegate nint RatioFn(nint obj, long* result);

    private IHook<RatioFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the strength ratio", () =>
        _hook = Patches.Hook<RatioFn>(Sig.Find(Signatures.StrengthRatio), (obj, result) =>
        {
            var maximum = *(long*)(obj + 0x150);
            *result = Ratio(maximum, maximum > 0 ? *(long*)(obj + 0x38) : 0);
            return (nint)result;
        }));

    /// <summary>
    /// The ratio of <paramref name="current"/> to <paramref name="maximum"/>: 0 when the maximum is not above 0;
    /// 100000 for the three values the game's leaf tests for with an unsigned comparison (the greatest and the two
    /// least a signed 64-bit number can be: it says 0xFFFFFFFF then, which its limit brings down to 100000); else
    /// the product with 100000 as it wraps, over the maximum, cut toward zero and kept at 100000 at most.
    /// </summary>
    internal static long Ratio(long maximum, long current)
    {
        if (maximum <= 0) return 0;
        var share = unchecked((ulong)current + 0x7FFFFFFFFFFFFFFEUL) > 0xFFFFFFFFFFFFFFFCUL ? 0xFFFFFFFF : unchecked(current * 100000) / maximum;
        return share < 100000 ? share : 100000;
    }
}
