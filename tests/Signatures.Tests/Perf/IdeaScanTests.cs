using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The has_idea trigger's scan on paper: the country's list of ideas read four entries at a time finds the idea wherever it is.</summary>
public class IdeaScanTests
{
    [Fact]
    public unsafe void TheIdeaIsFoundInEveryPlaceOfListsOfEveryLengthUpToThirtySeven()
    {
        for (var count = 1; count <= 37; count++)
        {
            var ideas = new long[count];
            for (var i = 0; i < count; i++) ideas[i] = 0x10000000 + i * 0x30;
            fixed (long* p = ideas)
            {
                for (var i = 0; i < count; i++)
                    Assert.Equal(1, IdeaScan.Holds((nint)p, count, (nint)(0x10000000 + i * 0x30)));
                Assert.Equal(0, IdeaScan.Holds((nint)p, count, (nint)0x7FDEAD00));
            }
        }
    }

    [Fact]
    public unsafe void NothingIsFoundInNoListAndThePlacesAreSharedByAddress()
    {
        fixed (long* p = new long[] { 0x12345678L })
        {
            Assert.Equal(0, IdeaScan.Holds(0, 1, (nint)0x12345678));
            Assert.Equal(0, IdeaScan.Holds((nint)p, 0, (nint)0x12345678));
            Assert.Equal(0, IdeaScan.Holds((nint)p, -1, (nint)0x12345678));
        }
        Assert.InRange(IdeaScan.PlaceOf(unchecked((nint)0x140000000)), 0, 2047);
        Assert.InRange(IdeaScan.PlaceOf(unchecked((nint)0x7FF000012340)), 0, 2047);
    }
}
