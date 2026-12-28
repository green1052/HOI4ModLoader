using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The square root in fixed point of 100000: the input is where the first argument points, the result goes where the
/// second points. The game's step-by-step approximation is worked out once per input and thread, then remembered in a
/// table of 2048 places with two entries each, so that an input met again on the thread is answered at once.
/// </summary>
internal sealed unsafe class SqrtMemo
{
    [Function(CallingConventions.Microsoft)] internal delegate nint SqrtFn(nint input, nint output);

    [ThreadStatic] private static Memo? _thread;

    private IHook<SqrtFn>? _hook;

    internal void Install(Logger log) =>
        Part.Try(log, "the fixed-point square root", () => _hook = Patches.Hook<SqrtFn>(Sig.Find(Signatures.FixedSqrt), (input, output) =>
        {
            *(long*)output = Root(*(long*)input, _thread ??= new Memo());
            return output;
        }));

    /// <summary>The root of <paramref name="value"/>: nothing for 1 or less, else what the memo holds or works out for it.</summary>
    internal static long Root(long value, Memo memo) => value <= 1 ? 0 : memo.GetOrCompute(value, Approximate);

    /// <summary>The root for the calling thread, which gets a memo of its own when it has none (the fixed-point square root's wrapper asks for it).</summary>
    internal long Root(long value) => Root(value, _thread ??= new Memo());

    // The game's multiplier for divisions by 100000: the high half of its product with x, shifted, made one larger when negative.
    private const long Multiplier = 0x29F16B11C6D1E109;

    /// <summary>What the game's multiply leaves for <paramref name="x"/>: its division by 100000 with <paramref name="shift"/> 14, by 200000 with 15.</summary>
    internal static long Div(long x, int shift)
    {
        var s = Math.BigMul(Multiplier, x, out _) >> shift;
        return s + (long)((ulong)s >> 63);
    }

    /// <summary>The game's own approximation of the root of <paramref name="v"/> in fixed point: a first estimate of half, then steps until the error is within a hundredth of the input.</summary>
    internal static long Approximate(long v)
    {
        unchecked
        {
            var estimate = v >= long.MaxValue ? 0xFFFFFFFF : Div(v * 100000, 15);
            var tolerance = Div(v * 1000, 14);
            for (; ; )
            {
                var error = Div(estimate * estimate, 14) - v;
                var twice = estimate + estimate;
                var step = twice != 0 && (ulong)(error + 0x7FFFFFFFFFFFFFFE) <= 0xFFFFFFFFFFFFFFFC ? error * 100000 / twice : 0xFFFFFFFF;
                estimate -= step;
                if (error <= tolerance && error >= -tolerance || step == 0) return estimate;
            }
        }
    }

    /// <summary>
    /// 2048 places of two entries each, the one found in the second way moved to the first; the key 0 has a place of
    /// its own. Each thread has one.
    /// </summary>
    internal sealed class Memo
    {
        internal const int Sets = 2048;
        private readonly long[] _keys = new long[2 * Sets], _values = new long[2 * Sets];
        private long _zero;
        private bool _hasZero;

        /// <summary>The place a key falls into: one in 2048, by the upper bits of its product with the golden ratio's.</summary>
        internal static int Place(long key) => (int)((ulong)key * 0x9E3779B97F4A7C15 >> 53) & (Sets - 1);

        /// <summary>The value of <paramref name="key"/>: the memo's, or <paramref name="compute"/>'s, which is then remembered in its place, pushing the first entry to the second way.</summary>
        internal long GetOrCompute(long key, Func<long, long> compute)
        {
            if (key == 0)
            {
                if (!_hasZero) { _zero = compute(0); _hasZero = true; }
                return _zero;
            }
            var set = Place(key) * 2;
            if (_keys[set] == key) return _values[set];
            if (_keys[set + 1] == key)
            {
                var hit = _values[set + 1];
                (_keys[set + 1], _keys[set]) = (_keys[set], key);
                (_values[set + 1], _values[set]) = (_values[set], hit);
                return hit;
            }
            var value = compute(key);
            if (_keys[set] == key) _values[set] = value;
            else
            {
                _keys[set + 1] = _keys[set];
                _values[set + 1] = _values[set];
                _keys[set] = key;
                _values[set] = value;
            }
            return value;
        }
    }
}
