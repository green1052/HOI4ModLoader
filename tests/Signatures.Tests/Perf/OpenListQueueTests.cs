using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The open list's queue wrap on paper: what the division gave for an index below the capacity is what the one-more-and-wrap gives, and the bytes are in the order that makes it so.</summary>
public class OpenListQueueTests
{
    /// <summary>The game's code: one more, and the signed remainder by the capacity (a negative index gets the capacity less the remainder).</summary>
    private static int Original(int index, int capacity)
    {
        var next = index + 1;
        return next >= 0 ? next % capacity : capacity - (-next % capacity);
    }

    /// <summary>The patch: eax is zeroed, the index is one more, and it becomes eax when it equals the capacity.</summary>
    private static int Patched(int index, int capacity)
    {
        var zero = 0;
        index = unchecked(index + 1);
        return index == capacity ? zero : index;
    }

    private static byte[] Hex(string bytes) => Convert.FromHexString(bytes.Replace(" ", ""));

    [Fact]
    public void ForEveryIndexBelowTheCapacityMovingOnByOneAndWrappingThereIsWhatTheSignedRemainderGave()
    {
        for (var capacity = 1; capacity <= 300; capacity++)
            for (var index = 0; index < capacity; index++)
                Assert.Equal(Original(index, capacity), Patched(index, capacity));
    }

    [Fact]
    public void BothReplacementsZeroFirstThenCountAndCompareSoTheConditionalMoveSeesTheCompare()
    {
        byte[] r14 = [0x31, 0xC0, 0x41, 0xFF, 0xC6, 0x45, 0x39, 0xFE, 0x44, 0x0F, 0x44, 0xF0, .. Enumerable.Repeat((byte)0x90, 17)];
        byte[] esi = [0x31, 0xC0, 0xFF, 0xC6, 0x44, 0x39, 0xFE, 0x0F, 0x44, 0xF0, .. Enumerable.Repeat((byte)0x90, 16)];
        Assert.Equal(r14, Hex(OpenListQueue.R14After));
        Assert.Equal(esi, Hex(OpenListQueue.EsiAfter));
        Assert.Equal(Hex(OpenListQueue.R14After).Length, Hex(OpenListQueue.R14Before).Length);
        Assert.Equal(Hex(OpenListQueue.EsiAfter).Length, Hex(OpenListQueue.EsiBefore).Length);
    }
}
