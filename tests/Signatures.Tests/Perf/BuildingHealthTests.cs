using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The building's health on paper: what the runtime's division gives is what the game's division instruction gives.</summary>
public unsafe class BuildingHealthTests
{
    /// <summary>The game's ratio as it is written: the damage over ten with the current level, both products unchecked, over the maximum's product.</summary>
    private static long Game(long damage, short most, short current)
    {
        if (most == 0) return 0;
        if (most == current) return 100000;
        var q = unchecked((ulong)damage + 0x7FFFFFFFFFFFFFFEUL) > 0xFFFFFFFFFFFFFFFCUL ? 0xFFFFFFFFL : unchecked(damage * 100000L) / 10000000L;
        var sum = unchecked(q + current * 100000L);
        if (unchecked((ulong)sum + 0x7FFFFFFFFFFFFFFEUL) > 0xFFFFFFFFFFFFFFFCUL) return 0xFFFFFFFF;
        return unchecked(unchecked(sum * 100000L) / unchecked(most * 100000L));
    }

    private static long Of(long damage, short most, short current)
    {
        var state = stackalloc byte[0x50];
        var self = stackalloc byte[0x20];
        *(nint*)(self + 0x18) = (nint)state;
        *(short*)(state + 0x40) = most;
        *(short*)(state + 0x42) = current;
        *(long*)(state + 0x48) = damage;
        return BuildingHealth.Ratio((nint)self);
    }

    [Fact]
    public void TheRatioIsWhatTheGamesDivisionGives()
    {
        long[] damages = [0, 1, -1, 9, 10, 12345, -99999, 100000, long.MinValue, long.MaxValue, long.MinValue + 3, long.MaxValue - 2, 90000000000000L, -90000000000000L, 93000000000000L, -93000000000000L];
        foreach (var damage in damages)
            for (short most = 1; most <= 12; most++)
                foreach (var current in new short[] { -3, 0, 1, 5, 12, 32767 })
                    Assert.Equal(Game(damage, most, current), Of(damage, most, current));
    }

    [Fact]
    public void WideValuesAgreeTooAndTheSpecialCasesHold()
    {
        var random = new Random(75);
        for (var i = 0; i < 20000; i++)
        {
            var damage = i % 4 == 0 ? random.NextInt64(long.MinValue / 2, long.MaxValue / 2) : random.Next(-1000000, 1000000);
            var most = (short)random.Next(1, 32768);
            var current = (short)random.Next(-3, 60);
            Assert.Equal(Game(damage, most, current), Of(damage, most, current));
        }
        var self = stackalloc byte[0x20];
        Assert.Equal(0, BuildingHealth.Ratio((nint)self));                                 // no state
        Assert.Equal(0, Of(12345, 0, 7));                                                  // no maximum
        Assert.Equal(100000, Of(12345, 5, 5));                                             // both levels the same
        Assert.Equal(100000, Of(long.MinValue, 5, 5));
        // Undamaged, a building of level 3 out of 10 is at 300000 over 100000.
        Assert.Equal(30000, Of(0, 10, 3));
        // A damage of 5000000 counts as half a level: level 5 of 10 comes to 55000.
        Assert.Equal(55000, Of(5000000, 10, 5));
    }
}
