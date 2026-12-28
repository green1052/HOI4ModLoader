using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The active resource on paper: what makes an item of a state count.</summary>
public unsafe class ActiveResourceTests
{
    private const int TagToIndex = 0x340, Table = 0x348, Countries = 0x310, Array = 0x368;

    [Fact]
    public void AnItemCountsWhenItsLevelIsAboveZeroAndItsBuildingIsFlaggedOrItIsOnTheOwnersList()
    {
        var game = new byte[0x400];
        var state = stackalloc byte[0x180];
        var country = stackalloc byte[0x1200];
        var list = stackalloc byte[0x7B0];
        var entries = stackalloc byte[0x20 * 3];
        var items = stackalloc nint[3];
        var item = stackalloc byte[0x208 * 3];
        var building = stackalloc byte[0x210];
        fixed (byte* g = game)
        {
            *(nint*)(g + TagToIndex) = (nint)(g + Table);
            *(nint*)(g + Countries) = (nint)(g + Array);
            *(nint*)(g + Array) = (nint)country;                           // the raw tag 1 names the country
            *(nint*)(country + 0x11F8) = (nint)list;
            *(nint*)(list + 0x7A0) = (nint)entries;
            *(int*)(list + 0x7AC) = 2;
            *(int*)(entries + 0x20) = 11;                                   // the id 11 is on the list, with its flag
            *(int*)(entries + 0x20 + 0x14) = 1;
            *(nint*)(state + 0x170) = (nint)items;
            *(int*)(state + 0xCC) = 1;                                      // the owner's tag, in place
            *(int*)(building + 0x204) = 1;                                  // the building's flag is set
            for (var i = 0; i < 3; i++) *(nint*)(item + 0x208 * i + 0x1E0) = (nint)building;
            *(short*)(item + 0x42) = 0;                                     // level 0 with the flagged building
            *(short*)(item + 0x208 + 0x42) = 2;                             // level 2
            *(int*)(item + 0x208 + 8) = 11;
            *(short*)(item + 2 * 0x208 + 0x42) = 3;                         // level 3 with the flagged building
            items[0] = (nint)item; items[1] = (nint)(item + 0x208); items[2] = (nint)(item + 2 * 0x208);

            for (var count = 0; count <= 3; count++)
            {
                *(int*)(state + 0x17C) = count;
                Assert.Equal((byte)(count >= 2 ? 1 : 0), ActiveResource.Has((nint)state, (nint)g, TagToIndex, Countries));
            }
            *(int*)(state + 0x17C) = 2;
            Assert.Equal((byte)1, ActiveResource.Has((nint)state, (nint)g, TagToIndex, Countries)); // the id 11 is on the list with its flag

            // The flagged building alone counts too.
            items[1] = (nint)(item + 2 * 0x208);
            Assert.Equal((byte)1, ActiveResource.Has((nint)state, (nint)g, TagToIndex, Countries));

            // Without the building's flag only the list decides.
            *(int*)(building + 0x204) = 0;
            items[1] = (nint)(item + 0x208);
            Assert.Equal((byte)1, ActiveResource.Has((nint)state, (nint)g, TagToIndex, Countries)); // the id 11 is on the list with its flag
            *(int*)(item + 0x208 + 8) = 10;
            Assert.Equal((byte)0, ActiveResource.Has((nint)state, (nint)g, TagToIndex, Countries)); // not on the list
            *(int*)(item + 0x208 + 8) = 11;
            *(int*)(entries + 0x20 + 0x14) = 0;
            Assert.Equal((byte)0, ActiveResource.Has((nint)state, (nint)g, TagToIndex, Countries)); // on the list without its flag
            *(int*)(entries + 0x20 + 0x14) = 1;
            *(int*)(list + 0x7AC) = 1;
            Assert.Equal((byte)0, ActiveResource.Has((nint)state, (nint)g, TagToIndex, Countries)); // the entry is past the count
            *(int*)(list + 0x7AC) = 2;
            *(short*)(item + 0x208 + 0x42) = -1;
            Assert.Equal((byte)0, ActiveResource.Has((nint)state, (nint)g, TagToIndex, Countries)); // a level below 1
        }
    }
}
