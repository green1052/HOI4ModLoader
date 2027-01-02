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
    [Function(CallingConventions.Microsoft)] internal delegate nint ScoreFn(nint score, nint result, nint context, long bonus);

    private const int Step = 100000, Count = 0x0C;
    private static JitLayout _game = null!;
    private nint _floor, _rate, _scale;
    private long* _step;
    private int* _day;
    private long* _dayScale;
    private IHook<SeriesFn>? _series;
    private IHook<MotorFn>? _motor;
    private IHook<ScoreFn>? _score;

    /// <summary>Installs the three leaves, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log, bool series, bool motorization, bool score)
    {
        if (series) Part.Try(log, "the supply score's series", () =>
        {
            var at = Sig.Find(Signatures.SupplySeries);
            ReadSeriesGlobals(at);
            _series = Patches.Hook<SeriesFn>(at, Series);
        });
        if (!motorization && !score) return;
        Part.Try(log, "the game's layout for the motorization", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        if (motorization) Part.Try(log, "the motorization's lookup", () =>
        {
            var at = Sig.Find(Signatures.SupplyMotorization);
            // imul rbx,[scale]: the global the mode scales.
            _scale = Global(at, 0xDE, [0x48, 0x0F, 0xAF, 0x1D]);
            _motor = Patches.Hook<MotorFn>(at, Motor);
        });
        if (score) Part.Try(log, "the supply score's evaluation", () =>
        {
            var at = Sig.Find(Signatures.SupplyScore);
            ReadSeriesGlobals(Sig.Find(Signatures.SupplySeries));
            var (day, dayScale) = ReadScore(at);
            _day = (int*)day;
            _dayScale = (long*)dayScale;
            _score = Patches.Hook<ScoreFn>(at, Score);
        });
    }

    /// <summary>The day (mov eax,[..]) and the day scale (imul rcx,[..]) the evaluation at <paramref name="at"/> reads.</summary>
    internal static (nint Day, nint DayScale) ReadScore(nint at) => (Global(at, 0xB2, [0x8B, 0x05]), Global(at, 0xCB, [0x48, 0x0F, 0xAF, 0x0D]));

    /// <summary>The three globals the series reads: the floor (mov rax,[..]), then the step (mov r10,[..]) and the rate (mov r8,[..]).</summary>
    private void ReadSeriesGlobals(nint at)
    {
        var (floor, step, rate) = SeriesGlobals(at);
        _floor = floor;
        _step = (long*)step;
        _rate = rate;
    }

    /// <summary>The same three globals of the series at <paramref name="at"/> (the floor, the step, the rate), for the parts that work the series out themselves.</summary>
    internal static (nint Floor, nint Step, nint Rate) SeriesGlobals(nint at) =>
        (Global(at, 0x0F, [0x48, 0x8B, 0x05]), Global(at, 0x26, [0x4C, 0x8B, 0x15]), Global(at, 0x32, [0x4C, 0x8B, 0x05]));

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

    private nint Score(nint score, nint result, nint context, long bonus)
    {
        if (score == 0 || result == 0 || context == 0) return _score!.OriginalFunction(score, result, context, bonus);
        *(long*)result = Evaluate(score, context, bonus, *_day, *_dayScale, *(long*)_floor, *_step, *(long*)_rate);
        return result;
    }

    /// <summary>
    /// The game's evaluation of a supply score. What it draws on is summed: the score's entries of 8 bytes (the count
    /// at 0x6C, the array at 0x60) name a hub node by id, whose object (the context's array at 0x108, the pointer at
    /// 0x80) carries a value at 0x138, halved for a type 1 and whole for a type 2; a value too large to halve is scaled
    /// instead. The sum goes through the falling series; the days since the score's day (the int at 0x94) times the day
    /// scale and the series of -100000 (a fixed point 1) come off, the bonus goes on, and nothing below 0 remains. That
    /// is scaled by what the score's part (0x48) leaves of 100000 over the three at 0x38, 0x20 and 0x48.
    /// </summary>
    internal static long Evaluate(nint score, nint context, long bonus, int day, long dayScale, long floor, long step, long rate)
    {
        long sum = 0;
        var count = *(int*)(score + 0x6C);
        var entries = *(byte**)(score + 0x60);
        var nodes = *(nint**)(*(nint*)(context + 0x108));
        if (count > 0 && entries != null && nodes != null)
        {
            var end = entries + count * 8L;
            for (var entry = entries; entry != end; entry += 8)
            {
                var type = entry[4];
                if (type != 1 && type != 2) continue;
                var id = *(int*)entry;
                if (id < 0 || nodes[id] == 0) continue;
                var node = *(nint*)(nodes[id] + 0x80);
                if (node == 0) continue;
                var value = *(long*)(node + 0x138);
                const long half = 1L << 45;
                sum += type == 1 ? value >= -half && value <= half ? value / 2 : unchecked(value * 50000) / 100000 : value;
            }
        }
        var whole = Series(sum, floor, step, rate) - unchecked((long)(day - *(int*)(score + 0x94)) * dayScale * 100000) / 100000 - Series(-100000, floor, step, rate) + bonus;
        var positive = whole > 0 ? whole : 0;
        var part = *(long*)(score + 0x48);
        var total = *(long*)(score + 0x38) + *(long*)(score + 0x20) + part;
        var factor = 100000L;
        if (total > 0)
        {
            var share = (ulong)part + 0x7FFFFFFFFFFFFFFEUL > 0xFFFFFFFFFFFFFFFCUL ? 0xFFFFFFFFL : unchecked(part * 100000) / total;
            var rest = 100000 - share;
            if (rest < 0) factor = 0;
            else if (rest <= 100000) factor = rest;
        }
        return unchecked(positive * factor) / 100000;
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
