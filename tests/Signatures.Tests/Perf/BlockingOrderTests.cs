using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The blocking order on paper: what the unit's own field and its orders say for each mode.</summary>
public unsafe class BlockingOrderTests
{
    private const int TagToIndex = 0x340, Countries = 0x310, Orders = 0x20, Count = 0x2C, Field = 0xA4, Kind = 8, Tag = 0x14, Diplomacy = 0xF88, Kept = 0x1F0;

    [Fact]
    public void AnOrderOfTheKindBlocksUnlessTheModeAsksForTheOrdersCountryToKeepNoCount()
    {
        var state = stackalloc byte[0x400];
        var table = stackalloc int[256];
        var countries = stackalloc nint[3];
        var orders = stackalloc nint[4];
        var order = stackalloc byte[0x20];
        var other = stackalloc byte[0x20];
        var country = stackalloc byte[0x1000];
        var diplomacy = stackalloc byte[0x200];
        var unit = stackalloc byte[0x100];
        var s = (nint)state;
        *(nint*)(state + TagToIndex) = (nint)table;
        *(nint*)(state + Countries) = (nint)countries;
        table[1] = 1; table[2] = 2;                                   // the raw tags 1 and 2 name the countries 1 and 2
        countries[1] = (nint)country;
        *(nint*)(country + Diplomacy) = (nint)diplomacy;
        *(nint*)(unit + Orders) = (nint)orders;
        *(int*)(unit + Field) = 0;
        *(uint*)(order + Kind) = 0x380A; *(int*)(order + Tag) = 1;
        *(uint*)(other + Kind) = 0x1234;

        // No orders: nothing blocks, whatever the mode.
        Assert.Equal((byte)0, BlockingOrder.Has((nint)unit, 0, s, TagToIndex, Countries));
        Assert.Equal((byte)0, BlockingOrder.Has((nint)unit, 1, s, TagToIndex, Countries));

        // An order of the kind says yes at once unless the mode is 1; then only while the order's country keeps a count of 0 or less.
        *(int*)(unit + Count) = 1; orders[0] = (nint)order;
        Assert.Equal((byte)1, BlockingOrder.Has((nint)unit, 0, s, TagToIndex, Countries));
        Assert.Equal((byte)1, BlockingOrder.Has((nint)unit, 2, s, TagToIndex, Countries));
        Assert.Equal((byte)1, BlockingOrder.Has((nint)unit, 1, s, TagToIndex, Countries)); // the count is 0
        *(int*)(diplomacy + Kept) = 1;
        Assert.Equal((byte)0, BlockingOrder.Has((nint)unit, 1, s, TagToIndex, Countries));
        *(int*)(diplomacy + Kept) = -1;
        Assert.Equal((byte)1, BlockingOrder.Has((nint)unit, 1, s, TagToIndex, Countries));

        // An order of another kind is passed over, and one of the kind further on is found.
        *(int*)(diplomacy + Kept) = 0;
        orders[0] = (nint)other; orders[1] = (nint)other; orders[2] = (nint)order; *(int*)(unit + Count) = 3;
        Assert.Equal((byte)1, BlockingOrder.Has((nint)unit, 0, s, TagToIndex, Countries));
        Assert.Equal((byte)1, BlockingOrder.Has((nint)unit, 1, s, TagToIndex, Countries));
        // A tag that names no country does not block.
        *(int*)(order + Tag) = 5;
        Assert.Equal((byte)0, BlockingOrder.Has((nint)unit, 1, s, TagToIndex, Countries));
        *(int*)(order + Tag) = 1;

        // The unit's own field says yes with the mode 0 before any order is looked at.
        *(int*)(unit + Count) = 0;
        *(int*)(unit + Field) = 1;
        Assert.Equal((byte)1, BlockingOrder.Has((nint)unit, 0, s, TagToIndex, Countries));
        Assert.Equal((byte)0, BlockingOrder.Has((nint)unit, 1, s, TagToIndex, Countries));
    }
}
