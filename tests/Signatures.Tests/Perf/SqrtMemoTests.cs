using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The fixed-point square root on paper: the game's steps end where its square, divided, is the input again, and the
/// memo answers the second time without working it out.
/// </summary>
public class SqrtMemoTests
{
    [Theory]
    [InlineData(2L)]
    [InlineData(3L)]
    [InlineData(10L)]
    [InlineData(999L)]
    [InlineData(100000L)]
    [InlineData(250000L)]
    [InlineData(123456789L)]
    [InlineData(6000000000L)]
    public void TheStepsEndWhereTheSquareDividedIsTheInputAgain(long v)
    {
        var r = SqrtMemo.Approximate(v);
        var tolerance = SqrtMemo.Div(v * 1000, 14);
        Assert.InRange(SqrtMemo.Div(r * r, 14) - v, -tolerance, tolerance); // the game stops here: its square, divided, is the input
        Assert.InRange(Math.Abs(r - Math.Sqrt((double)v * 100000)), 0, Math.Sqrt((double)v * 100000) * 2); // and lands within a factor of two of the root
    }

    [Fact]
    public void OneAndLessAreNothingAndTheDivisionsAreTheGames()
    {
        var memo = new SqrtMemo.Memo();
        Assert.Equal(0, SqrtMemo.Root(1, memo));
        Assert.Equal(0, SqrtMemo.Root(0, memo));
        Assert.Equal(0, SqrtMemo.Root(-7, memo));
        Assert.Equal(100000, SqrtMemo.Div(100000L * 100000, 14));
        Assert.Equal(50000, SqrtMemo.Div(100000L * 100000, 15));
        Assert.Equal(-3, SqrtMemo.Div(-300000, 14));
        Assert.InRange(SqrtMemo.Approximate(100000000L), 3160000L, 3165000L); // the root of a thousand is near 31.62
        Assert.Equal(SqrtMemo.Approximate(123456789L), SqrtMemo.Root(123456789L, memo));
    }

    [Fact]
    public void TheMemoWorksAValueOutOnceAndMovesTheSecondWayToTheFirst()
    {
        var memo = new SqrtMemo.Memo();
        var computed = 0;
        long Compute(long key) { computed++; return key * 2; }

        Assert.Equal(84, memo.GetOrCompute(42, Compute));
        Assert.Equal(84, memo.GetOrCompute(42, Compute));
        Assert.Equal(1, computed);

        // A key that shares 42's place: found in the second way once, in the first from then on.
        var mate = Enumerable.Range(1, 100000).Select(i => (long)i).First(k => k != 42 && SqrtMemo.Memo.Place(k) == SqrtMemo.Memo.Place(42));
        Assert.Equal(mate * 2, memo.GetOrCompute(mate, Compute));
        Assert.Equal(2, computed);
        Assert.Equal(42 * 2, memo.GetOrCompute(42, Compute));   // pushed to the second way, still known, and back in the first
        Assert.Equal(mate * 2, memo.GetOrCompute(mate, Compute));
        Assert.Equal(42 * 2, memo.GetOrCompute(42, Compute));
        Assert.Equal(2, computed);

        Assert.Equal(9, memo.GetOrCompute(0, _ => 9));           // the key 0 has a place of its own
        Assert.Equal(9, memo.GetOrCompute(0, _ => 10));
        Assert.InRange(SqrtMemo.Memo.Place(long.MinValue), 0, SqrtMemo.Memo.Sets - 1);
        Assert.InRange(SqrtMemo.Memo.Place(long.MaxValue), 0, SqrtMemo.Memo.Sets - 1);
    }
}
