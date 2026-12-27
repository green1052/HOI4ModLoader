using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The flags' index on paper: the places its table gets, what it answers for a container's entries, and when a
/// lookup goes back to the game's own walk.
/// </summary>
public class FlagIndexTests
{
    private const int Size = FlagIndex.EntrySize, Id = FlagIndex.EntryId;

    /// <summary>Entries of 48 bytes with their ids at +8, each surrounded by bytes that are no id.</summary>
    private static byte[] Entries(params uint[] ids)
    {
        var bytes = new byte[ids.Length * Size];
        for (var i = 0; i < ids.Length; i++)
        {
            bytes[i * Size + Id - 1] = 0xFF;
            BitConverter.GetBytes(ids[i]).CopyTo(bytes, i * Size + Id);
            bytes[i * Size + Id + 4] = 0xFF;
        }
        return bytes;
    }

    [Fact]
    public void TheTableHasTwiceTheEntriesPlusOnePlacesSixtyFourAtTheLeast()
    {
        Assert.Equal(16, FlagIndex.Least);
        Assert.Equal(16384, FlagIndex.Most);
        Assert.Equal(64, FlagIndex.Table.Capacity(0));
        Assert.Equal(64, FlagIndex.Table.Capacity(31));     // 63 places would do
        Assert.Equal(128, FlagIndex.Table.Capacity(32));    // 65
        Assert.Equal(65536, FlagIndex.Table.Capacity(16384));
    }

    [Fact]
    public unsafe void EveryFlagIsFoundByItsEntryAndOfTwoWithOneIdTheFirstIsGiven()
    {
        var ids = new uint[200];
        for (var i = 0; i < ids.Length; i++) ids[i] = (uint)(i * 7919 + 3);
        ids[150] = ids[40];
        fixed (byte* p = Entries(ids))
        {
            var table = new FlagIndex.Table();
            table.Build((nint)p, ids.Length);
            for (var i = 0; i < ids.Length; i++)
                Assert.Equal((nint)(p + (i == 150 ? 40 : i) * Size), table.Probe((nint)p, ids.Length, ids[i]));
            Assert.Equal((nint)0, table.Probe((nint)p, ids.Length, 1u));
            Assert.Equal((nint)0, table.Probe((nint)p, ids.Length, uint.MaxValue));
        }
    }

    [Fact]
    public unsafe void AnEntryThatNoLongerHasItsIndexedIdIsLookedForByTheGamesWalk()
    {
        var bytes = Entries(10, 20, 30);
        fixed (byte* p = bytes)
        {
            var table = new FlagIndex.Table();
            table.Build((nint)p, 3);
            Assert.Equal((nint)(p + 2 * Size), table.Probe((nint)p, 3, 30u));
            // The container changed under the index: an indexed id is given by the walk, the first entry with it, wherever it is now.
            BitConverter.GetBytes(30u).CopyTo(bytes, Id);
            BitConverter.GetBytes(99u).CopyTo(bytes, 2 * Size + Id);
            Assert.Equal((nint)p, table.Probe((nint)p, 3, 30u));
            Assert.Equal((nint)0, table.Probe((nint)p, 3, 10u));              // its entry now holds another id: nothing
            Assert.Equal((nint)(p + Size), table.Probe((nint)p, 3, 20u));    // untouched
            Assert.Equal((nint)(p + 2 * Size), FlagIndex.Linear((nint)p, 3, 99u)); // what the game's walk would say; the index was not told
        }
    }

    [Fact]
    public unsafe void TheGamesWalkGivesTheFirstEntryWithTheIdAndNothingForAnEmptyContainer()
    {
        fixed (byte* p = Entries(5, 6, 5))
        {
            Assert.Equal((nint)(p + Size), FlagIndex.Linear((nint)p, 3, 6u));
            Assert.Equal((nint)p, FlagIndex.Linear((nint)p, 3, 5u));
            Assert.Equal((nint)0, FlagIndex.Linear((nint)p, 3, 7u));
            Assert.Equal((nint)0, FlagIndex.Linear((nint)p, 0, 5u));
            Assert.Equal((nint)0, FlagIndex.Linear(0, 3, 5u));
        }
    }
}
