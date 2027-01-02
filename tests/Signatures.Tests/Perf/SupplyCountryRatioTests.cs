using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The supply shares to the countries on paper: the share and the values over 100000 are what the game's divisions give, and the consumers find and append their entries as the game does.</summary>
public unsafe class SupplyCountryRatioTests
{
    private static readonly long[] Values = [0, 1, 2, 99999, 100000, 100001, 99999999999L, 92233720368547L, 92233720368548L, -1, -2, -99999, -92233720368547L, -92233720368548L, long.MaxValue, long.MaxValue - 1, long.MinValue, long.MinValue + 1, long.MinValue + 2];
    private static readonly long[] Kept = [0, 1, -1, 2, -2, 100000, 99999999999L, long.MaxValue, long.MinValue + 2];

    /// <summary>The game's share: its sentinel check answers 0xFFFFFFFF, which the limit takes to 100000; else the product over what is left, at most 100000.</summary>
    private static long Game(long value, long kept)
    {
        if (unchecked((ulong)value + 0x7FFFFFFFFFFFFFFEUL) > 0xFFFFFFFFFFFFFFFCUL) return 100000;
        var ratio = unchecked(value * 100000) / (value - kept);
        return ratio < 100000 ? ratio : 100000;
    }

    [Fact]
    public void TheShareIsWhatTheGamesDivisionGives()
    {
        foreach (var value in Values)
            foreach (var kept in Kept)
                if (value != kept && !(value == long.MinValue / 100000 && value - kept == -1))
                    Assert.Equal(Game(value, kept), SupplyCountryRatio.Ratio(value, value - kept, kept));
        var random = new Random(7);
        for (var i = 0; i < 100000; i++)
        {
            var value = i % 2 == 0 ? random.Next(-1000000, 1000000) : random.NextInt64(long.MinValue / 2, long.MaxValue / 2);
            var kept = i % 3 == 0 ? 0 : random.NextInt64(long.MinValue / 2, long.MaxValue / 2);
            if (value == kept || unchecked(value * 100000) == long.MinValue && value - kept == -1) continue;
            Assert.Equal(Game(value, kept), SupplyCountryRatio.Ratio(value, value - kept, kept));
        }
    }

    [Fact]
    public void TheSentinelAndTheFixedShares()
    {
        var far = long.MinValue + 5;                                                             // what the node keeps, so that 5 is left of it
        Assert.Equal(100000, SupplyCountryRatio.Ratio(long.MaxValue, 5, long.MaxValue - 5));      // a sentinel: the game's 0xFFFFFFFF, cut to 100000
        Assert.Equal(100000, SupplyCountryRatio.Ratio(long.MinValue, 5, long.MinValue - far));
        Assert.Equal(100000, SupplyCountryRatio.Ratio(long.MinValue + 1, 5, long.MinValue - far + 1));
        Assert.Equal(0, SupplyCountryRatio.Ratio(0, -7, 7));
        Assert.Equal(100000, SupplyCountryRatio.Ratio(50, 10, 40));                            // a value at or above what is left of it
        Assert.Equal(100000, SupplyCountryRatio.Ratio(-50, -50, 0));                           // a node that keeps nothing: the value over itself
        Assert.Equal(30000, SupplyCountryRatio.Ratio(3, 10, -7));                              // 3 times 100000 over 10
        Assert.Equal(-30000, SupplyCountryRatio.Ratio(-3, 10, -13));
    }

    [Fact]
    public void TheValuesOver100000AreTheGameSMagicDivision()
    {
        static long Game(long first, long second) => unchecked(first * second) / 100000;
        foreach (var first in Values.Append(100000L))
            foreach (var second in Values)
                if (unchecked(first * second) != long.MinValue) Assert.Equal(Game(first, second), SupplyCountryRatio.Over(first, second));
        for (var i = 0; i < 50000; i++)
        {
            var first = Random.Shared.NextInt64(long.MinValue / 1000000, long.MaxValue / 1000000);
            var second = i % 2 == 0 ? Random.Shared.NextInt64(long.MinValue, long.MaxValue) : Random.Shared.Next(-1000, 1000);
            Assert.Equal(Game(first, second), SupplyCountryRatio.Over(first, second));
        }
        Assert.Equal(12345, SupplyCountryRatio.Over(100000, 12345));                            // the whole value
        Assert.Equal(-12345, SupplyCountryRatio.Over(100000, -12345));
    }

    [Fact]
    public void ATagSKeyIsItsCountrySApartFromTheTagZero()
    {
        int[] table = [0, 5, 5, 7];                                                             // tags 1 and 2 are one country (index 5)
        fixed (int* tags = table)
        {
            Assert.Equal(5, SupplyCountryRatio.Key(1, tags));
            Assert.Equal(5, SupplyCountryRatio.Key(2, tags));
            Assert.Equal(7, SupplyCountryRatio.Key(3, tags));
            Assert.Equal(1L << 33, SupplyCountryRatio.Key(0, tags));
            Assert.Equal((1L << 32) | 3, SupplyCountryRatio.Key(3, null));                       // no game state: the tag itself, apart from 0
            Assert.Equal(1L << 33, SupplyCountryRatio.Key(0, null));
        }
    }

    [Fact]
    public void TheConsumersFindTheirEntriesAndANewOneIsAppended()
    {
        // A node with room for four entries, two of them there: { tag 2, 10 } and { tag 5, 20 }; the tag table makes tags 1 and 2 one country.
        var node = (byte*)NativeMemory.AllocZeroed(0xE8);
        var entries = (byte*)NativeMemory.Alloc(4 * 0x30);
        new Span<byte>(entries, 4 * 0x30).Fill(0xAB);
        *(nint*)(node + 0xB8) = (nint)entries;
        *(int*)(node + 0xC0) = 4;
        *(int*)(node + 0xC4) = 2;
        *(uint*)entries = 2;
        *(long*)(entries + 8) = 10;
        *(uint*)(entries + 0x30) = 5;
        *(long*)(entries + 0x30 + 8) = 20;
        int[] table = [0, 9, 9, 0, 0, 4, 0, 6];
        // Three consumers of 0x28 bytes: tag 1 (the country of tag 2) with 50000, tag 7 (no entry) with 7, tag 5 with -100000.
        var consumers = (byte*)NativeMemory.AllocZeroed(3 * 0x28);
        *(uint*)(consumers + 4) = 1;
        *(long*)(consumers + 0x18) = 50000;
        *(uint*)(consumers + 0x28 + 4) = 7;
        *(long*)(consumers + 0x28 + 0x18) = 7;
        *(uint*)(consumers + 2 * 0x28 + 4) = 5;
        *(long*)(consumers + 2 * 0x28 + 0x18) = -100000;
        fixed (int* tags = table)
        {
            SupplyCountryRatio.Distribute(node, 30000, consumers, 3, tags);                        // the share 0.3
            Assert.Equal(10 + 15000, *(long*)(entries + 8));                                      // tag 1 is the country of tag 2: onto its entry
            Assert.Equal(3, *(int*)(node + 0xC4));                                                // tag 7 got a new entry at the end
            Assert.Equal(7u, *(uint*)(entries + 2 * 0x30));
            Assert.Equal(2, *(long*)(entries + 2 * 0x30 + 8));                                     // 7 times 30000 over 100000, cut
            Assert.Equal(0, *(long*)(entries + 2 * 0x30 + 0x10));
            Assert.Equal(0, *(long*)(entries + 2 * 0x30 + 0x18));
            Assert.Equal(100000, *(long*)(entries + 2 * 0x30 + 0x20));
            Assert.Equal(0, *(long*)(entries + 2 * 0x30 + 0x28));
            Assert.Equal(0xABABABABu, *(uint*)(entries + 2 * 0x30 + 4));                          // the four bytes after the tag are the game's to leave
            Assert.Equal(20 - 30000, *(long*)(entries + 0x30 + 8));
            Assert.Equal(unchecked((long)0xABABABABABABABABUL), *(long*)(entries + 3 * 0x30 + 8)); // the fourth place is not touched

            SupplyCountryRatio.Distribute(node, 100000, consumers, 3, tags);                      // the share 1: the values as they are
            Assert.Equal(10 + 15000 + 50000, *(long*)(entries + 8));
            Assert.Equal(2 + 7, *(long*)(entries + 2 * 0x30 + 8));
            Assert.Equal(20 - 30000 - 100000, *(long*)(entries + 0x30 + 8));
            Assert.Equal(3, *(int*)(node + 0xC4));
        }
    }

    [Fact]
    public void AFullListGrowsByHalfAgain()
    {
        Assert.Equal(1, SupplyCountryRatio.Room(0, 0));
        Assert.Equal(2, SupplyCountryRatio.Room(1, 1));
        Assert.Equal(4, SupplyCountryRatio.Room(3, 3));
        Assert.Equal(6, SupplyCountryRatio.Room(4, 4));
        Assert.Equal(12, SupplyCountryRatio.Room(8, 8));
    }

    [Fact]
    public void TheSharesAreFoundAtTheirBeginningInTheInstalledGame()
    {
        var game = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = game.FindAll(Performance.Signatures.SupplyCountryRatio, 1)[0];
        Assert.Equal(0x12B6280, at - game.Base);
        var (scale, helper) = SupplyCountryRatio.Parts(at);
        Assert.Equal(0x33F3E60, scale - game.Base);
        Assert.Equal(0x129D0F0, helper - game.Base);
    }
}
