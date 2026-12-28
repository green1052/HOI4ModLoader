using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The leaves on paper: what each reads for a made-up game state, country, tag and sparse map, and when the game is asked instead.</summary>
public unsafe class LeafBypassTests
{
    private const int TagToIndex = 0x340, Countries = 0x310, Table = 0x348, Array = 0x368;

    /// <summary>A game state whose tag table (inside it, at +0x348) maps the raw tags 1, 2 and 3 to 0, 3 and 1, and whose country array (at +0x368) holds four countries.</summary>
    private static byte[] World()
    {
        var state = new byte[0x400];
        fixed (byte* s = state)
        {
            *(nint*)(s + TagToIndex) = (nint)(s + Table);
            *(nint*)(s + Countries) = (nint)(s + Array);
            *(int*)(s + Table + 4) = 0;
            *(int*)(s + Table + 8) = 3;
            *(int*)(s + Table + 12) = 1;
            for (var i = 0; i < 4; i++) *(nint*)(s + Array + 8 * i) = 0x10000000 + i * 0x40;
        }
        return state;
    }

    [Fact]
    public void ATagsIndexIsTheTablesEntryOrTheTagItselfWithoutAGameState()
    {
        var state = World();
        var minusOne = stackalloc int[1];
        minusOne[0] = -1;
        fixed (byte* s = state, t = new byte[8])
        {
            *(int*)t = 3;
            Assert.Equal(1u, LeafBypass.Index((nint)s, TagToIndex, (nint)t));
            *(int*)t = 2;
            Assert.Equal(3u, LeafBypass.Index((nint)s, TagToIndex, (nint)t));
            *(int*)t = 7;
            Assert.Equal(0u, LeafBypass.Index((nint)s, TagToIndex, (nint)t)); // the table's entry is 0 there
            Assert.Equal(7u, LeafBypass.Index(0, TagToIndex, (nint)t));       // without a game state the tag itself
            Assert.Equal(0xFFFFFFFFu, LeafBypass.Index(0, TagToIndex, (nint)minusOne)); // -1 as a raw tag stays -1
        }
    }

    [Fact]
    public void TheCountryOfTheTag0IsTheFirstCountryAndOfAnotherTheEntryOfItsIndex()
    {
        var state = World();
        fixed (byte* s = state, t = new byte[8])
        {
            *(int*)t = 0;
            Assert.Equal((nint)0x10000000, LeafBypass.Country((nint)s, TagToIndex, Countries, (nint)t));
            *(int*)t = 2;
            Assert.Equal((nint)0x100000C0, LeafBypass.Country((nint)s, TagToIndex, Countries, (nint)t)); // index 3
            *(int*)t = 3;
            Assert.Equal((nint)0x10000040, LeafBypass.Country((nint)s, TagToIndex, Countries, (nint)t)); // index 1
        }
    }

    [Fact]
    public void ACachedTradeInfluenceIsTheEntrysValueAndNothingWhenNoneIsCached()
    {
        var country = stackalloc byte[0x100];
        var tag = stackalloc byte[8];
        var entries = stackalloc long[4];
        long result;
        *(int*)(tag + 4) = 2;
        entries[2] = 12345;
        *(nint*)(country + 0xF0) = (nint)entries;
        *(int*)(country + 0xFC) = 0;
        Assert.Equal((nint)(&result), LeafBypass.Influence((nint)country, (nint)(&result), (nint)tag));
        Assert.Equal(0L, result);
        *(int*)(country + 0xFC) = 3;
        Assert.Equal((nint)(&result), LeafBypass.Influence((nint)country, (nint)(&result), (nint)tag));
        Assert.Equal(12345L, result);
    }

    [Fact]
    public void AProvinceWithAnEntryIsGivenAndOneWithoutIsTheGamesInsertion()
    {
        var map = stackalloc byte[0x20];
        var slots = stackalloc int[8];
        var entries = stackalloc byte[0xD8 * 3];
        *(nint*)map = (nint)slots;
        *(nint*)(map + 0x18) = (nint)entries;
        slots[0] = -1;
        slots[1] = 2;
        slots[2] = 0;
        Assert.Equal((nint)0, LeafBypass.Sparse((nint)map, 0));                 // no entry yet: the game inserts it
        Assert.Equal((nint)(entries + 0xD8 * 2), LeafBypass.Sparse((nint)map, 1)); // the second entry's address, in place
        Assert.Equal((nint)entries, LeafBypass.Sparse((nint)map, 2));
        slots[1] = -1;
        Assert.Equal((nint)0, LeafBypass.Sparse((nint)map, 1));
        slots[1] = int.MinValue;
        Assert.Equal((nint)0, LeafBypass.Sparse((nint)map, 1));
    }
}
