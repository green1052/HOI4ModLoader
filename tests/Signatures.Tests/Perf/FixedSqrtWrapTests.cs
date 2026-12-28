using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The fixed-point square root's wrapper on paper: its two ranges give the root of the value they stand for, with the game's own approximation underneath.</summary>
public class FixedSqrtWrapTests
{
    private static readonly SqrtMemo Sqrt = new();

    /// <summary>The wrapper with the game's own approximation in place of the memo: the same arithmetic.</summary>
    private static long Game(long value)
    {
        long Root(long v) => v <= 1 ? 0 : SqrtMemo.Approximate(v);
        if (value <= 10000) return SqrtMemo.Div(unchecked(Root(unchecked(value * 100)) * 10000), 14);
        var steps = 0;
        while (value >= 3000000000) { value = unchecked(value * 1000) / 100000; steps++; }
        var root = Root(value);
        for (var i = 0; i < steps; i++) root = unchecked(root * 10);
        return root;
    }

    [Fact]
    public void TheWrapperIsWhatTheGamesArithmeticGives()
    {
        foreach (var value in new[] { 0L, 1, 2, 9999, 10000, 10001, 100000, 2999999999, 3000000000, 3000000001, 3_000_000_000_000, long.MaxValue / 2, long.MaxValue / 1000 })
            Assert.Equal(Game(value), FixedSqrtWrap.Root(value, Sqrt));
        Assert.Equal(0, FixedSqrtWrap.Root(-5, Sqrt));
    }

    [Fact]
    public void TheSmallRangeAndTheNothingAreCertain()
    {
        Assert.Equal(0, FixedSqrtWrap.Root(0, Sqrt));
        Assert.Equal(0, FixedSqrtWrap.Root(-5, Sqrt));                            // a negative input is a hundred times a negative: nothing
        // Up to 10000 the root of a hundred times the value is taken: 10000 gives the root of 1000000 (10), scaled by a tenth.
        Assert.Equal(SqrtMemo.Div(SqrtMemo.Root(1000000, new SqrtMemo.Memo()) * 10000, 14), FixedSqrtWrap.Root(10000, Sqrt));
        Assert.Equal(SqrtMemo.Root(100000, new SqrtMemo.Memo()), FixedSqrtWrap.Root(100000, Sqrt));   // above the small range without a scaling step: the root as it is
    }
}
