using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The units' supply weight on paper: a province's flags from its units, the tag table and the threshold.</summary>
public unsafe class SupplyUnitWeightTests
{
    private const int Need = 0x98, Value = 0xA8;
    private const ulong Target = 0x1234_5678_9ABC_DEF0;

    /// <summary>
    /// The tag table: the tag 1 is the country 3 (no ally), the tags 2 and 5 the country 0, the tag 3 the ally 1 and
    /// the tag 4 the ally 2 (the target's country); the look-up table of the allies.
    /// </summary>
    private static readonly uint[] Table = [0, 3, 0, 1, 2, 0];
    private static readonly byte[] Allied = [0, 1, 1, 0];

    private static byte Flags(long need, long above, uint tag, params (uint Tag, byte Bit, ulong Target)[] units)
    {
        var province = (byte*)NativeMemory.AllocZeroed(0xB8);
        var pointers = (byte**)NativeMemory.AllocZeroed((nuint)(Math.Max(1, units.Length) * sizeof(byte*)));
        *(long*)(province + Need) = need;
        *(long*)(province + Value) = above;
        *(int*)(province + 0x24) = units.Length;
        *(byte***)(province + 0x18) = pointers;
        for (var i = 0; i < units.Length; i++)
        {
            var unit = (byte*)NativeMemory.AllocZeroed(0x190);
            var definition = (byte*)NativeMemory.AllocZeroed(0xD8);
            definition[0xD2] = units[i].Bit;
            *(byte**)(unit + 0xB8) = definition;
            *(uint*)(unit + 0x188) = units[i].Tag;
            *(ulong*)(unit + 0xD0) = units[i].Target;
            pointers[i] = unit;
        }
        fixed (uint* table = Table)
        fixed (byte* allied = Allied)
            return SupplyUnitWeight.Province(province, allied, tag, tag != 0 ? table[tag] : 0, 2, Target, 100000, table, Need, Value);
    }

    /// <summary>A province whose every unit counts (the value above which every unit counts is 100000).</summary>
    private static byte Of(long need, uint tag, params (uint, byte, ulong)[] units) => Flags(need, 100000, tag, units);

    [Fact]
    public void WithoutANeedTheFlagsAreZero()
    {
        Assert.Equal(0, Of(0, 2, (3, 0, 0)));
        Assert.Equal(0, Of(-5, 2, (2, 0, 0), (3, 0, 0)));
    }

    [Fact]
    public void TheUnitsOfTheCountrySetTheFirstBit()
    {
        Assert.Equal(1, Of(50000, 2, (2, 0, 0)));
        Assert.Equal(1, Of(50000, 2, (5, 0, 0)));                                   // the same country through another tag
        Assert.Equal(1, Of(50000, 0, (0, 0, 0)));                                   // the tag 0 matches itself
        Assert.Equal(0, Of(50000, 0, (2, 0, 0)));                                   // and no other, be it of the country 0
        Assert.Equal(0, Of(50000, 2, (1, 0, 0)));                                   // a country that is no ally does not count
        Assert.Equal(1, Of(100000, 2, (3, 0, 0), (4, 0, 0), (2, 0, 0)));             // allies under the threshold of 3, then one of the country's
    }

    [Fact]
    public void AlliesCountTowardsTheThresholdAndNameTheTarget()
    {
        // Ten units of a need of 20000 times 100000: the threshold is 2. The allies are the tags 3 and 4; the target is among the tag 4's.
        (uint, byte, ulong)[] ten = [.. Enumerable.Repeat(((uint)3, (byte)0, 0UL), 8), (4, 0, 0), (3, 0, 0)];
        Assert.Equal(2, Of(20000, 2, ten));                                           // reached, no target
        Assert.Equal(3, Of(20000, 2, [.. ten.Take(9), (2, 0, 0)]));                   // reached, and a unit of the country after it
        Assert.Equal(6, Of(20000, 2, (4, 0, Target)));                                // the target among the allies
        Assert.Equal(2, Of(20000, 2, (4, 0, Target - 1)));                            // another value is not the target
        Assert.Equal(6, Of(20000, 2, (3, 0, 0), (4, 0, Target)));                     // the threshold, then the target
        Assert.Equal(6, Of(20000, 2, (4, 0, Target), (3, 0, 0)));                     // the target first, then the threshold
        Assert.Equal(7, Of(20000, 2, (3, 0, 0), (4, 0, Target), (2, 0, 0)));          // all three bits
        // Not reached (the second unit is passed over below the value): the allies alone give 2, or 6 with the target.
        Assert.Equal(2, Flags(20000, 99999, 2, (4, 1, 0), (3, 0, 0)));
        Assert.Equal(6, Flags(20000, 99999, 2, (4, 1, Target), (3, 0, 0)));
    }

    [Fact]
    public void BelowTheValueAUnitCountsOnlyWithItsDefinitionsBit()
    {
        Assert.Equal(1, Of(50000, 2, (2, 0, 0)));                                   // at the value: every unit counts
        Assert.Equal(0, Flags(50000, 99999, 2, (2, 0, 0)));                          // below it without the bit
        Assert.Equal(1, Flags(50000, 99999, 2, (2, 1, 0)));
        Assert.Equal(1, Flags(50000, 99999, 2, (2, 3, 0)));                          // bit 0 among others
        Assert.Equal(2, Flags(50000, 99999, 2, (3, 1, 0), (2, 2, 0)));               // the ally counts, the country's unit does not
    }

    [Fact]
    public void TheThresholdIsTheCountTimesTheNeedOver100000TwiceAndAtLeastOne()
    {
        Assert.Equal(2, SupplyUnitWeight.Threshold(10, 20000, 100000));
        Assert.Equal(1, SupplyUnitWeight.Threshold(1, 199999, 100000));                  // the first division cuts off
        Assert.Equal(1, SupplyUnitWeight.Threshold(1, 99999, 100000));                   // the least
        Assert.Equal(100, SupplyUnitWeight.Threshold(1, 10000000, 100000));
        Assert.Equal(1, SupplyUnitWeight.Threshold(0, 50000, 100000));
        Assert.Equal(1, SupplyUnitWeight.Threshold(3, 100000, -7));                      // negative: rounded down, then the least
        Assert.Equal(1, SupplyUnitWeight.Threshold(3, long.MaxValue / 2, 1));             // the count times the need wraps in 64 bits
        Assert.Equal(1, SupplyUnitWeight.Threshold(3, 100000, 0));
    }
}
