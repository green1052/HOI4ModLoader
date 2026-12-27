using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The equipment stockpile on paper: read two pairs at a time, it says whether nothing is in it and how much of an equipment is.</summary>
public class EquipStockpileTests
{
    private static long[] Pairs(params (nint First, long Second)[] pairs)
    {
        var flat = new long[pairs.Length * 2];
        for (var i = 0; i < pairs.Length; i++)
        {
            flat[2 * i] = (long)pairs[i].First;
            flat[2 * i + 1] = pairs[i].Second;
        }
        return flat;
    }

    [Fact]
    public unsafe void AllZeroHoldsWhileNoPairHoldsAnythingAndFailsFromTheFirstThatDoes()
    {
        fixed (long* p = Pairs(((nint)0x11000, 0L), ((nint)0x12000, 0L), ((nint)0x13000, 5L), ((nint)0x14000, 0L)))
        {
            Assert.True(EquipStockpile.SecondAllZero((nint)p, 0));
            Assert.True(EquipStockpile.SecondAllZero((nint)p, 2));
            Assert.False(EquipStockpile.SecondAllZero((nint)p, 3));
            Assert.False(EquipStockpile.SecondAllZero((nint)p, 4));
        }
        fixed (long* p = Pairs(((nint)0x11000, 0L), ((nint)0x12000, 0L), ((nint)0x13000, 0L)))
            Assert.True(EquipStockpile.SecondAllZero((nint)p, 3));
    }

    [Fact]
    public unsafe void TheAmountIsThatOfTheFirstPairWithTheArchetypeAndNothingWithout()
    {
        var first = (nint)0x11000;
        var second = (nint)0x12000;
        fixed (long* p = Pairs((first, 15000L), (second, 42000L), (first, 7L)))
        {
            Assert.True(EquipStockpile.First((nint)p, 3, first, out var amount));
            Assert.Equal(15000L, amount);
            Assert.True(EquipStockpile.First((nint)p, 3, second, out amount));
            Assert.Equal(42000L, amount);
            Assert.False(EquipStockpile.First((nint)p, 3, (nint)0xDEAD, out amount));
            Assert.Equal(0L, amount);
            Assert.False(EquipStockpile.First((nint)p, 0, first, out _));
            // The last pair alone, and lists of every length up to three.
            Assert.True(EquipStockpile.First((nint)p, 1, first, out _));
            Assert.True(EquipStockpile.First((nint)p, 2, second, out _));
            Assert.True(EquipStockpile.First((nint)p, 3, first, out amount));
            Assert.Equal(15000L, amount);
        }
    }
}
