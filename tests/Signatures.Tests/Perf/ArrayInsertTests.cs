using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The arrays' insert on paper: the pairs from the index move up by one, one by one or in one move, and only a function whose far part swaps pairs is taken.</summary>
public class ArrayInsertTests
{
    private static ulong Pair(uint low, uint high) => low | (ulong)high << 32;

    [Fact]
    public unsafe void ThePairsFromTheIndexMoveUpAndTheNewOneIsPutThereWhetherFewOrMany()
    {
        fixed (ulong* data = new ulong[40])
        fixed (byte* array = new byte[0x18])
        fixed (ulong* value = new ulong[1])
        {
            *(nint*)array = (nint)data;
            *(int*)(array + 8) = 40;
            *value = Pair(7, 8);
            // Thirty pairs, each (0x11110000 + i, 0x22220000 + i), filled again before every insert.
            static void Fill(byte* array, ulong* data)
            {
                *(int*)(array + 0xC) = 30;
                for (var i = 0; i < 30; i++) data[i] = Pair(0x11110000u + (uint)i, 0x22220000u + (uint)i);
            }

            // At the end: nothing moves.
            Fill(array, data);
            Assert.Equal((nint)(data + 30), ArrayInsert.Insert(array, 30, (byte*)value));
            Assert.Equal(Pair(7, 8), data[30]);
            Assert.Equal(Pair(0x1111001Du, 0x2222001Du), data[29]);
            Assert.Equal(31, *(int*)(array + 0xC));

            // 16 pairs after the index: one by one.
            Fill(array, data);
            Assert.Equal((nint)(data + 14), ArrayInsert.Insert(array, 14, (byte*)value));
            Assert.Equal(Pair(7, 8), data[14]);
            Assert.Equal(Pair(0x1111000Eu, 0x2222000Eu), data[15]);
            Assert.Equal(Pair(0x1111001Du, 0x2222001Du), data[30]);
            Assert.Equal(31, *(int*)(array + 0xC));

            // 17 pairs after the index: one move.
            Fill(array, data);
            Assert.Equal((nint)(data + 13), ArrayInsert.Insert(array, 13, (byte*)value));
            Assert.Equal(Pair(7, 8), data[13]);
            Assert.Equal(Pair(0x1111000Du, 0x2222000Du), data[14]);
            Assert.Equal(Pair(0x1111001Du, 0x2222001Du), data[30]);
            Assert.Equal(31, *(int*)(array + 0xC));

            // The start: the whole array moves.
            Fill(array, data);
            Assert.Equal((nint)data, ArrayInsert.Insert(array, 0, (byte*)value));
            Assert.Equal(Pair(7, 8), data[0]);
            Assert.Equal(Pair(0x11110000u, 0x22220000u), data[1]);
            Assert.Equal(Pair(0x1111001Du, 0x2222001Du), data[30]);
            Assert.Equal(31, *(int*)(array + 0xC));
        }
    }
    [Fact]
    public unsafe void WithoutRoomOrWithTheIndexOutOfRangeTheGameOwnInsertRuns()
    {
        fixed (ulong* data = new ulong[4])
        fixed (byte* array = new byte[0x18])
        fixed (ulong* value = new ulong[1])
        {
            *(nint*)array = (nint)data;
            *(int*)(array + 8) = 4;
            *(int*)(array + 0xC) = 4;
            Assert.Null(ArrayInsert.Insert(array, 2, (byte*)value));
            Assert.Equal(4, *(int*)(array + 0xC));
            *(int*)(array + 0xC) = 2;
            Assert.Null(ArrayInsert.Insert(array, 3, (byte*)value));
            Assert.Null(ArrayInsert.Insert(array, -1, (byte*)value));
            Assert.Equal(2, *(int*)(array + 0xC));
        }
    }

    [Fact]
    public unsafe void OnlyAFarPartThatSwapsPairsWithinReachMakesTheInsertOneToTake()
    {
        // The root with its jump at +0x20 to a far part 0x100 bytes in.
        fixed (byte* code = new byte[0x400])
        {
            code[0x20] = 0x0F;
            code[0x21] = 0x85;
            *(int*)(code + 0x22) = 0x100 - 0x26;
            Assert.False(ArrayInsert.Swaps(code));

            // sub r10,8 with mov r8d,[r10+4] right after it, 28 bytes after it, and once too far.
            byte[] sub = [0x49, 0x83, 0xEA, 0x08], read = [0x41, 0x8B, 0x42, 0x04];
            sub.AsSpan().CopyTo(new Span<byte>(code + (0x100), 4));
            read.AsSpan().CopyTo(new Span<byte>(code + (0x100 + 4), 4));
            Assert.True(ArrayInsert.Swaps(code));
            new Span<byte>(code + 0x104, 32).Clear();
            read.AsSpan().CopyTo(new Span<byte>(code + (0x100 + 28), 4));
            Assert.True(ArrayInsert.Swaps(code));
            new Span<byte>(code + 0x104, 32).Clear();
            read.AsSpan().CopyTo(new Span<byte>(code + (0x100 + 29), 4));
            Assert.False(ArrayInsert.Swaps(code));
            new Span<byte>(code + 0x100, 64).Clear();

            // Another register read (mov eax,[r10+4]) is not it; the shape at the end of the window is.
            read[2] = 0x40;
            sub.AsSpan().CopyTo(new Span<byte>(code + (0x100), 4));
            read.AsSpan().CopyTo(new Span<byte>(code + (0x104), 4));
            Assert.False(ArrayInsert.Swaps(code));
            read[2] = 0x42;
            new Span<byte>(code + 0x100, 64).Clear();
            sub.AsSpan().CopyTo(new Span<byte>(code + (0x260 - 36), 4));
            read.AsSpan().CopyTo(new Span<byte>(code + (0x260 - 32), 4));
            Assert.True(ArrayInsert.Swaps(code));
            new Span<byte>(code + 0x260 - 36, 64).Clear();
            sub.AsSpan().CopyTo(new Span<byte>(code + (0x260 - 35), 4));
            read.AsSpan().CopyTo(new Span<byte>(code + (0x260 - 31), 4));
            Assert.False(ArrayInsert.Swaps(code));
        }
    }
}
