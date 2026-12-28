using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The supply series and the motorization on paper: what the series adds up at once is what the game's loop adds up
/// a step at a time, and four pairs at a time find the pair that one by one does.
/// </summary>
public unsafe class SupplyMathTests
{
    /// <summary>
    /// The game's series as it is written: a negative amount takes the floor, or as much as the rate allows (at most
    /// 1000000 steps); then the loop takes 100000 of the amount at a time with the rate, which falls by the step.
    /// </summary>
    private static long Game(long amount, long floor, long step, long rate)
    {
        if (amount < 0 && floor > 0) return floor;
        long most = 1000000;
        if (step != 0)
        {
            var until = (ulong)(0x7FFFFFFFFFFFFFFEL + rate) > 0xFFFFFFFFFFFFFFFCL ? 0xFFFFFFFFL : unchecked(rate * 100000) / step;
            if (until < most) most = until;
        }
        var remaining = amount >= 0 ? amount : most;
        if (remaining <= 0 || rate <= 0) return 0;
        long sum = 0;
        while (remaining > 0 && rate > 0)
        {
            var share = (ulong)remaining < 100000UL ? remaining : 100000;
            remaining -= 100000;
            sum += unchecked(share * rate) / 100000;
            rate = unchecked(rate - step);
        }
        return sum;
    }

    [Fact]
    public void TheSeriesIsWhatTheGamesLoopAddsUp()
    {
        long[] amounts = [-5000, -1, 0, 1, 99999, 100000, 100001, 250000, 123456789, 1000000000];
        long[] floors = [-1, 0, 1, 77, 1000000000];
        long[] steps = [0, 1, 100, 33333, 100000, 1000000, 1L << 40, -7];
        long[] rates = [0, -1, 1, 99999, 100000, 123456789, 1L << 42, 1L << 43, (1L << 43) + 1, long.MaxValue - 5];
        foreach (var amount in amounts)
            foreach (var floor in floors)
                foreach (var step in steps)
                    foreach (var rate in rates)
                        Assert.Equal(Game(amount, floor, step, rate), SupplyMath.Series(amount, floor, step, rate));
    }

    [Fact]
    public void TheSeriesIsWhatTheGamesLoopAddsUpForWideValues()
    {
        var random = new Random(2026);
        for (var i = 0; i < 20000; i++)
        {
            var amount = (long)random.NextInt64(0, 1_000_000_000) * (i % 7 == 0 ? -1 : 1);
            var floor = i % 3 == 0 ? random.NextInt64(-5, 100) : 0;
            var step = i % 5 == 0 ? 0 : random.NextInt64(long.MinValue / 4, long.MaxValue / 4);
            var rate = random.NextInt64(long.MinValue / 4, long.MaxValue / 4);
            Assert.Equal(Game(amount, floor, step, rate), SupplyMath.Series(amount, floor, step, rate));
        }
    }

    [Fact]
    public void ThreeStepsOfAFallingRateAndAHalfOne()
    {
        // 250000: steps of 1000, 900 and then 50000 of 800, which is 400.
        Assert.Equal(2300, SupplyMath.Series(250000, 0, 100, 1000));
        // A negative amount takes the floor while it is above 0.
        Assert.Equal(77, SupplyMath.Series(-1, 77, 100, 1000));
        // Without a floor it is what the rate allows: 150000 of the amount, so a step of 1500 and one of 500 over half a step, which is 250.
        Assert.Equal(1500 + 250, SupplyMath.Series(-1, 0, 1000, 1500));
        Assert.Equal(0, SupplyMath.Series(500000, 0, 100, 0));
        Assert.Equal(0, SupplyMath.Series(500000, 0, 100, -1));
    }

    [Fact]
    public void FourPairsAtATimeFindTheFirstPairOfACountryAsOneByOneDoes()
    {
        var random = new Random(7);
        var pairs = (byte*)Marshal.AllocHGlobal(8 * 64);
        for (var count = 0; count <= 40; count++)
        {
            for (var i = 0; i < count; i++)
            {
                *(int*)(pairs + 8 * i) = random.Next(0, 12) - 2;
                pairs[8 * i + 4] = (byte)random.Next(0, 5);
                *(uint*)(pairs + 8 * i + 5) = 0xFFFFFFFF; // padding that must not be taken for a country
            }
            for (uint key = 0; key < 16; key++)
            {
                byte expected = 9;
                for (var i = 0; i < count; i++)
                    if (*(uint*)(pairs + 8 * i) == key) { expected = pairs[8 * i + 4]; break; }
                Assert.Equal(expected, SupplyMath.Mode(pairs, count, key, 9));
            }
            // The first pair of a country comes first, whatever its mode.
            for (var i = 0; i < count; i++) *(uint*)(pairs + 8 * i) = 3;
            Assert.Equal((byte)(count > 0 ? pairs[4] : 9), SupplyMath.Mode(pairs, count, 3, 9));
        }
        Marshal.FreeHGlobal((nint)pairs);
    }

    [Fact]
    public void AHighBitCountryIsNotSignedWhenItIsLookedFor()
    {
        var pairs = stackalloc byte[8 * 5];
        *(uint*)(pairs + 8 * 3) = 0x80000000;
        pairs[8 * 3 + 4] = 2;
        Assert.Equal((byte)2, SupplyMath.Mode(pairs, 5, 0x80000000, 1));
        Assert.Equal((byte)1, SupplyMath.Mode(pairs, 5, 0x7FFFFFFF, 1));
        Assert.Equal((byte)1, SupplyMath.Mode(pairs, 0, 0x80000000, 1));
    }

    /// <summary>
    /// A score with three entries: node 1 (type 1, its 200000 halved), node 2 (type 2, its 50000 whole) and node 7
    /// (type 3, nothing); the score's day 10, its part 25000 of 10000 and 65000.
    /// </summary>
    private sealed class SupplyScore : IDisposable
    {
        private readonly byte* _block = (byte*)NativeMemory.AllocZeroed(0x800);
        internal readonly nint Score, Context;
        internal long this[int offset] { set => *(long*)(Score + offset) = value; }

        internal SupplyScore()
        {
            Score = (nint)_block;
            Context = (nint)(_block + 0x100);
            var entries = _block + 0x80;
            *(byte**)(Score + 0x60) = entries;
            *(int*)(Score + 0x6C) = 3;
            (entries[0], entries[4]) = (1, 1);
            (entries[8], entries[12]) = (2, 2);
            (entries[16], entries[20]) = (7, 3);
            var nodes = (nint*)(_block + 0x400);
            *(nint*)(Context + 0x108) = (nint)(_block + 0x180); // a slot holding the array's address
            *(nint*)(_block + 0x180) = (nint)nodes;
            nodes[1] = (nint)(_block + 0x500);
            nodes[2] = (nint)(_block + 0x520);
            *(nint*)(_block + 0x500 + 0x80) = (nint)(_block + 0x540);
            *(nint*)(_block + 0x520 + 0x80) = (nint)(_block + 0x580);
            *(long*)(_block + 0x540 + 0x138) = 200000;
            *(long*)(_block + 0x580 + 0x138) = 50000;
            *(int*)(Score + 0x94) = 10;
            this[0x48] = 25000;
            this[0x38] = 10000;
            this[0x20] = 65000;
        }

        public void Dispose() => NativeMemory.Free(_block);
    }

    [Fact]
    public void ASupplyScoreIsEvaluatedFromItsNodesTheDaysAndItsPart()
    {
        using var score = new SupplyScore();
        // The sum 150000 through a series that passes it whole, less two days of 5000 and the series' floor for a fixed
        // point 1, plus the bonus: 111000; three quarters of it for the score's part of the total.
        Assert.Equal(83250, SupplyMath.Evaluate(score.Score, score.Context, 1000, 12, 5000, 30000, 0, 100000));
        // A smaller total: 25000 of 35000 leaves 28572 of 100000.
        score[0x20] = 0;
        Assert.Equal(31714, SupplyMath.Evaluate(score.Score, score.Context, 1000, 12, 5000, 30000, 0, 100000));
        // Nothing below 0.
        Assert.Equal(0, SupplyMath.Evaluate(score.Score, score.Context, -1000000, 12, 5000, 30000, 0, 100000));
        // A part too large for the game's checked share (the whole of a total that is only it): nothing.
        score[0x38] = 0;
        score[0x48] = long.MaxValue;
        Assert.Equal(0, SupplyMath.Evaluate(score.Score, score.Context, 1000, 12, 5000, 30000, 0, 100000));
    }

    [Fact]
    public void TheEvaluationsDayAndScaleAreDataOfTheInstalledGameAndItsSeriesTheSeriesHook()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = image.FindAll(Performance.Signatures.SupplyScore)[0];
        var (day, scale) = SupplyMath.ReadScore(at);
        Assert.True(image.InData(day, 4));
        Assert.True(image.InData(scale, 8));
        // The two calls to the series (lea rcx,[rsp+58h]; call and lea rcx,[rsp+60h]; call) reach the hooked function.
        var series = image.FindAll(Performance.Signatures.SupplySeries)[0];
        foreach (var offset in new[] { 0x9C, 0xAD })
        {
            var call = at + offset;
            Assert.Equal((byte)0xE8, *(byte*)call);
            Assert.Equal(series, call + 5 + *(int*)(call + 1));
        }
    }
}
