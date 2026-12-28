using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The supply distance's division on paper: the stub's ways of dividing give what the game's division instruction gives.</summary>
public class SupplyDistanceTests
{
    private static readonly long[] Distances = [0, 1, 2, 3, -1, -3, -4, 100000, -100000, 1L << 31, 1L << 32, (1L << 45) - 1, 1L << 45, 1L << 47, -(1L << 47), long.MaxValue, long.MaxValue - 1, long.MinValue, long.MinValue + 1, long.MinValue + 2];
    private static readonly long[] Divisors = [1, 2, 3, 100000, -1, -3, 1L << 31, 1L << 32, (1L << 32) - 1, -(1L << 32), long.MaxValue, long.MinValue + 1];

    [Fact]
    public void EveryWayOfTheStubIsWhatTheDivisionInstructionGives()
    {
        foreach (var distance in Distances)
            foreach (var divisor in Divisors)
                Assert.Equal(SupplyDistance.Game(distance, divisor), SupplyDistance.Share(distance, divisor));
        var random = new Random(12);
        for (var i = 0; i < 50000; i++)
        {
            var distance = i % 3 == 0 ? random.Next(-100000, 100000) : random.NextInt64(long.MinValue / 100000, long.MaxValue / 100000);
            var divisor = i % 4 == 0 ? random.Next(-1000, 1000) : random.NextInt64(long.MinValue / 2, long.MaxValue / 2);
            if (divisor == 0 || distance == 0 || distance == long.MinValue || distance == long.MaxValue || distance == long.MinValue + 1) continue;
            Assert.Equal(SupplyDistance.Game(distance, divisor), SupplyDistance.Share(distance, divisor));
        }
    }

    [Fact]
    public void TheSentinelsAndTheShortcuts()
    {
        Assert.Equal(-1, SupplyDistance.Share(long.MaxValue, 7));                 // the game's check rejects the distance
        Assert.Equal(-1, SupplyDistance.Share(long.MinValue, 7));
        Assert.Equal(-1, SupplyDistance.Share(long.MinValue + 1, 7));
        Assert.Equal(7 * 100000, SupplyDistance.Share(7, 1));                      // the divisor 1: the product as it is
        Assert.Equal(-7 * 100000, SupplyDistance.Share(-7, 1));
        Assert.Equal(0, SupplyDistance.Share(0, 5));                               // the distance 0
        Assert.Equal((uint)3_000_000_000 / 7, SupplyDistance.Share(30000, 7));     // 32 bits: both operands fit
        Assert.Equal(unchecked((long)3_000_000_000 / 7), SupplyDistance.Game(30000, 7));
        Assert.Equal(SupplyDistance.Game(long.MinValue / 100000, 1000), SupplyDistance.Share(long.MinValue / 100000, 1000));
    }
}
