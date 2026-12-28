using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The find in an int array on paper: every position, every length, the target for an empty array and 0 when it is not there.</summary>
public class Int32ArrayFindTests
{
    [Fact]
    public unsafe void EveryPositionOfEveryLengthUpToTwentyIsFoundAndAMissingTargetIsNot()
    {
        var values = new int[40];
        for (var i = 0; i < values.Length; i++) values[i] = 1000 + i * 3;
        fixed (int* data = values)
        {
            for (var length = 1; length <= 40; length++)
            {
                for (var i = 0; i < length; i++) Assert.Equal(i, Int32ArrayFind.Index(data, length, values[i]));
                Assert.Equal(-1, Int32ArrayFind.Index(data, length, 999));
                Assert.Equal(-1, Int32ArrayFind.Index(data, length, 1000 + length * 3)); // just past the end
            }
            // The first of two equal ones; negative numbers and the smallest int.
            *(int*)(data + 5) = -7;
            *(int*)(data + 9) = -7;
            Assert.Equal(5, Int32ArrayFind.Index(data, 12, -7));
            *(int*)(data + 3) = int.MinValue;
            Assert.Equal(3, Int32ArrayFind.Index(data, 12, int.MinValue));
        }
    }

    [Fact]
    public unsafe void TheGameStateReturnsTheTargetForAnEmptyArrayAndZeroWhenItIsNotThere()
    {
        fixed (byte* memory = new byte[0x400])
        {
            int* data = (int*)(memory + 0x100);
            data[0] = 4; data[1] = 5; data[2] = 6;
            *(nint*)(memory + 0x340) = (nint)data;
            *(int*)(memory + 0x34C) = 0;
            Assert.Equal(42, Int32ArrayFind.FindIn(memory, 42));
            *(int*)(memory + 0x34C) = 3;
            Assert.Equal(1, Int32ArrayFind.FindIn(memory, 5));
            Assert.Equal(0, Int32ArrayFind.FindIn(memory, 7));
            Assert.Equal(0, Int32ArrayFind.FindIn(memory, 4)); // index 0 and "not there" are both 0
            *(int*)(memory + 0x34C) = -2;
            Assert.Equal(0, Int32ArrayFind.FindIn(memory, 5));
        }
    }
}
