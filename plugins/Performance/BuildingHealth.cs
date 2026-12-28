using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A building's health as a share of 100000: the game works it out with two division instructions; here the division
/// by the small maximum is left to the runtime, which multiplies instead, and only a sum too large for that takes
/// the game's own expression.
/// </summary>
internal sealed unsafe class BuildingHealth
{
    [Function(CallingConventions.Microsoft)] internal delegate nint RatioFn(nint self, nint result);

    private IHook<RatioFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the building's health", () => _hook = Patches.Hook<RatioFn>(Sig.Find(Signatures.BuildingHealth), (self, result) =>
    {
        *(long*)result = Ratio(self);
        return result;
    }));

    /// <summary>
    /// The health of the building's state (the object at +0x18): its maximum and current level (16-bit at +0x40 and
    /// +0x42) and its damage (at +0x48). Without a state or with a maximum of 0 it is 0; with both levels the same,
    /// 100000; else the damage over ten with the current level times 100000, over the maximum. A damage or a sum the
    /// game's overflow check rejects gives 0xFFFFFFFF, as in the game.
    /// </summary>
    internal static long Ratio(nint self)
    {
        var state = *(nint*)(self + 0x18);
        if (state == 0) return 0;
        var most = *(short*)(state + 0x40);
        if (most == 0) return 0;
        var current = *(short*)(state + 0x42);
        if (most == current) return 100000;
        var damage = *(long*)(state + 0x48);
        var q = unchecked((ulong)damage + 0x7FFFFFFFFFFFFFFEUL) > 0xFFFFFFFFFFFFFFFCUL ? 0xFFFFFFFFL : unchecked(damage * 100000L) / 10000000L;
        var sum = unchecked(q + current * 100000L);
        if (unchecked((ulong)sum + 0x7FFFFFFFFFFFFFFEUL) > 0xFFFFFFFFFFFFFFFCUL) return 0xFFFFFFFF;
        // Sums up to this size cannot overflow the game's product, so the shorter division gives the game's answer.
        const long limit = 90000000000000L;
        return sum >= -limit && sum <= limit ? sum / most : unchecked(sum * 100000L) / (most * 100000L);
    }
}
