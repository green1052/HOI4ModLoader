using System.Runtime.Intrinsics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Two leaves of the hourly supply update. A supply score sums a falling rate over an amount in steps of 100000: the
/// full steps are added up at once, and only a last partial step, a huge rate, or a step of 0 or less is left to the
/// game's own loop. A country's motorization is the mode byte of the first entry for the country in a list of
/// (country, mode) pairs, which is looked for four entries at a time instead of twice one by one.
/// </summary>
internal sealed unsafe class SupplyMath
{
    [Function(CallingConventions.Microsoft)] internal delegate nint SeriesFn(nint result, long amount);
    [Function(CallingConventions.Microsoft)] internal delegate nint MotorFn(nint modes, nint result, uint tag, byte defaultMode);

    private const int Step = 100000, Count = 0x0C;
    private static JitLayout _game = null!;
    private nint _floor, _rate, _scale;
    private long* _step;
    private IHook<SeriesFn>? _series;
    private IHook<MotorFn>? _motor;

    /// <summary>Installs the two leaves, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log, bool series, bool motorization)
    {
        if (series) Part.Try(log, "the supply score's series", () =>
        {
            var at = Sig.Find(Signatures.SupplySeries);
            // mov rax,[floor] is the value a negative amount takes; mov r10,[step] and mov r8,[rate] come next.
            _floor = Global(at, 0x0F, [0x48, 0x8B, 0x05]);
            _step = (long*)Global(at, 0x26, [0x4C, 0x8B, 0x15]);
            _rate = Global(at, 0x32, [0x4C, 0x8B, 0x05]);
            _series = Patches.Hook<SeriesFn>(at, Series);
        });
        if (!motorization) return;
        Part.Try(log, "the game's layout for the motorization", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the motorization's lookup", () =>
        {
            var at = Sig.Find(Signatures.SupplyMotorization);
            // imul rbx,[scale]: the global the mode scales.
            _scale = Global(at, 0xDE, [0x48, 0x0F, 0xAF, 0x1D]);
            _motor = Patches.Hook<MotorFn>(at, Motor);
        });
    }

    /// <summary>The global a rip-relative instruction at <paramref name="offset"/> of <paramref name="at"/> names, when its opcode is as expected.</summary>
    private static nint Global(nint at, int offset, byte[] opcode)
    {
        var code = (byte*)at + offset;
        if (!new ReadOnlySpan<byte>(code, opcode.Length).SequenceEqual(opcode)) throw new InvalidOperationException($"the global is not read at +{offset:X}");
        return (nint)(code + opcode.Length + 4) + *(int*)(code + opcode.Length);
    }

    private nint Series(nint result, long amount)
    {
        *(long*)result = Series(amount, *(long*)_floor, *_step, *(long*)_rate);
        return result;
    }

    private nint Motor(nint modes, nint result, uint tag, byte defaultMode)
    {
        // A tag that is not 0 names a country: its index is the tag table's entry; the tag 0 is the country 0.
        var key = 0u;
        if (tag != 0) key = *(uint*)(*(nint*)(*(nint*)_game.GameState + _game.TagToIndex) + 4L * (int)tag);
        var mode = Mode((byte*)*(nint*)modes, *(int*)(modes + Count), key, defaultMode);
        if (mode > 2) return _motor!.OriginalFunction(modes, result, tag, defaultMode);
        // The modes scale a global: none, half of it, or all of it.
        var scale = *(long*)_scale;
        *(long*)result = mode == 0 ? 0 : unchecked((mode == 1 ? 50000L : 100000L) * scale) / 100000;
        return result;
    }

    /// <summary>
    /// The sum over the amount of a rate that falls by the step for every 100000 of it, each step adding its share
    /// of the rate (the game's loop). The full steps add up to their count times the rate less the step's triangle;
    /// the last partial step, a rate of 2^43 or more, a step of 0 or less, or a count above 100000 is the game's own
    /// loop. A negative amount takes the floor when it is above 0, else as much as the rate allows, at most 1000000.
    /// </summary>
    internal static long Series(long amount, long floor, long step, long rate)
    {
        if (amount < 0 && floor > 0) return floor;
        var most = 1000000L;
        if (step != 0)
        {
            // The step the rate would run out at, as the game's division with its overflow check gives it.
            var until = (ulong)(0x7FFFFFFFFFFFFFFEL + rate) > 0xFFFFFFFFFFFFFFFCL ? 0xFFFFFFFFL : unchecked(rate * Step) / step;
            if (until < most) most = until;
        }
        var remaining = amount >= 0 ? amount : most;
        if (remaining <= 0 || rate <= 0) return 0;
        if (rate < 1L << 43 && step > 0)
        {
            // The full steps there is amount for, or rate for: the rate stays above 0 for one more than its falls.
            var full = Math.Min(remaining / Step, (rate - 1) / step + 1);
            if (full <= 100000)
            {
                var sum = unchecked(full * rate - full * (full - 1) / 2 * step);
                var rest = remaining - full * Step;
                var restRate = unchecked(rate - full * step);
                if (rest > 0 && restRate > 0) sum += unchecked(rest * restRate) / Step;
                return sum;
            }
        }
        long total = 0;
        while (remaining > 0 && rate > 0)
        {
            var share = remaining < Step ? remaining : Step;
            remaining -= Step;
            total += unchecked(share * rate) / Step;
            rate = unchecked(rate - step);
        }
        return total;
    }

    /// <summary>The mode of the first pair whose country is the key, four pairs at a time; the default when there is none.</summary>
    internal static byte Mode(byte* pairs, int count, uint key, byte defaultMode)
    {
        var mode = defaultMode;
        if (count <= 0) return mode;
        var end = pairs + 8L * count;
        var wanted = Vector128.Create((int)key);
        var p = pairs;
        while (p + 32 <= end)
        {
            // Each 16 bytes hold two pairs, a country at 0 and 8 with its mode 4 bytes after it: the equal bits are one per int, so the countries are bits 0 and 2.
            var first = Vector128.Equals(Vector128.LoadUnsafe(ref *(int*)p), wanted).ExtractMostSignificantBits() & 5;
            var second = Vector128.Equals(Vector128.LoadUnsafe(ref *(int*)(p + 16)), wanted).ExtractMostSignificantBits() & 5;
            if ((first & 1) != 0) return p[4];
            if ((first & 4) != 0) return p[12];
            if ((second & 1) != 0) return p[20];
            if ((second & 4) != 0) return p[28];
            p += 32;
        }
        for (; p < end; p += 8)
            if (*(uint*)p == key) return p[4];
        return mode;
    }
}
