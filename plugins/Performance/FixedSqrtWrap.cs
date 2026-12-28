using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The square root of a fixed-point value with a range far beyond the plain root's: up to 10000 the root of a
/// hundred times the value, scaled back by a tenth; above, the value scaled down by a thousandth (a hundred
/// thousandths, a thousand times) while it is 3000000000 or more, the root taken of that and scaled up by ten for
/// every step. The root itself is the memoised one (<see cref="SqrtMemo"/>), as in the game's function.
/// </summary>
internal sealed unsafe class FixedSqrtWrap
{
    [Function(CallingConventions.Microsoft)] internal delegate long* WrapFn(long* input, long* output);

    private IHook<WrapFn>? _hook;

    internal void Install(Logger log, SqrtMemo sqrt) => Part.Try(log, "the fixed-point square root's wrapper", () =>
        _hook = Patches.Hook<WrapFn>(Sig.Find(Signatures.FixedSqrtWrap), (input, output) =>
        {
            *output = Root(*input, sqrt);
            return output;
        }));

    /// <summary>The game's wrapper: what it leaves in its output for the input.</summary>
    internal static long Root(long value, SqrtMemo sqrt)
    {
        if (value <= 10000) return SqrtMemo.Div(unchecked(sqrt.Root(unchecked(value * 100)) * 10000), 14);
        var steps = 0;
        while (value >= 3000000000)
        {
            value = unchecked(value * 1000) / 100000;
            steps++;
        }
        var root = sqrt.Root(value);
        for (var i = 0; i < steps; i++) root = unchecked(root * 10);
        return root;
    }
}
