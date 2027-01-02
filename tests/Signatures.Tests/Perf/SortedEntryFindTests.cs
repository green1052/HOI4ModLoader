using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The sorted entries' find on paper: a key between two entries gives the end, a key present gives its entry, the array read by entries.</summary>
public class SortedEntryFindTests
{
    private static unsafe void Entry(byte* first, int i, uint low, uint high, int value) =>
        (*(uint*)(first + 12 * i + 4), *(uint*)(first + 12 * i + 8), *(int*)(first + 12 * i)) = (low, high, value);

    [Fact]
    public unsafe void EveryKeyIsFoundAndTheOnesBetweenGiveTheEnd()
    {
        fixed (byte* memory = new byte[0x400])
        {
            var array = memory;
            var first = memory + 0x10;
            *(nint*)array = (nint)first;
            var count = 33;
            *(int*)(array + 0x0C) = count;
            for (var i = 0; i < count; i++) Entry(first, i, (uint)(2 * i + 1), 0, i); // odd keys 1, 3, 5 ... in the low word (at +4), the high word 0
            var end = first + 12L * count;
            for (var i = 0; i < count; i++)
            {
                ulong key = (ulong)(uint)(2 * i + 1);
                Assert.Equal((nint)(first + 12 * i), (nint)SortedEntryFind.FindIn(array, key));
                Assert.Equal((nint)(first + 12 * i), (nint)SortedEntryFind.Lower(first, count, key));
                Assert.Equal((nint)end, (nint)SortedEntryFind.FindIn(array, key + 1)); // between this and the next: the end
                Assert.Equal((nint)(first + 12 * (i + 1)), (nint)SortedEntryFind.Lower(first, count, key + 1)); // though the lower bound is the next entry
                Assert.Equal((nint)(first + 12 * (i + 1)), (nint)SortedEntryFind.Lower(first, count, key + 1));
            }
            Assert.Equal((nint)end, (nint)SortedEntryFind.FindIn(array, 0));
            Assert.Equal((nint)first, (nint)SortedEntryFind.Lower(first, count, 0));
            // The high word orders first: every key with the high word 1 is above all of these (high word 0).
            Assert.Equal((nint)end, (nint)SortedEntryFind.FindIn(array, 0x1_0000_0000UL));
            Assert.Equal((nint)end, (nint)SortedEntryFind.Lower(first, count, 0x1_0000_0000UL));
            *(int*)(array + 0x0C) = 0;
            Assert.Equal((nint)first, (nint)SortedEntryFind.FindIn(array, 1));
            *(int*)(array + 0x0C) = -3;
            Assert.Equal((nint)first, (nint)SortedEntryFind.FindIn(array, 1));
        }
    }
}
