using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The sort of 16-byte items, the fill of 16-bit words, the ring buffer's sum and the supply leaf's scaling on paper.</summary>
public class SortFillLeavesTests
{
    [Fact]
    public unsafe void ItemsAreSortedStablyByInsertionAndByTheMergeSort()
    {
        var random = new Random(7);
        var managed = new SortItem16.Item[300];
        fixed (SortItem16.Item* items = managed)
        {
            for (var round = 0; round < 60; round++)
            {
                var count = round < 2 ? round : random.Next(1, 301);
                var keys = random.Next(0, 6) == 0 ? 3 : 50; // few keys now and then, so equal keys meet
                for (var i = 0; i < count; i++)
                    items[i] = new() { A = (ushort)random.Next(keys), B = (ushort)random.Next(keys), Pad = (uint)i, C = random.Next(keys) };
                var copy = managed.Take(count).ToArray();
                SortItem16.Sort(items, count);
                var expected = copy.OrderBy(x => ((uint)x.A << 16) | x.B).ThenBy(x => x.C).ToArray(); // a stable sort, as the game's
                for (var i = 0; i < count; i++)
                {
                    Assert.Equal(((uint)expected[i].A << 16) | expected[i].B, ((uint)items[i].A << 16) | items[i].B);
                    Assert.Equal(expected[i].C, items[i].C);
                    Assert.Equal(expected[i].Pad, items[i].Pad); // the padding moves with its item: the order of equal keys kept
                }
            }
        }
    }

    [Fact]
    public unsafe void WordsAreFilledForEveryCountAndValueAndNothingBeyond()
    {
        var memory = (ushort*)NativeMemory.Alloc(160, 2);
        try
        {
            foreach (var value in new ushort[] { 0, 0xFFFF, 0x1234, 0xABAB, 0x00FF, 0xFF00 })
                for (var count = 0; count <= 70; count++)
                {
                    NativeMemory.Fill(memory, 160 * 2, 0x5A);
                    FillU16.Fill(memory + 3, memory + 3 + count, value);
                    for (var i = 0; i < 160; i++) Assert.Equal(i >= 3 && i < 3 + count ? value : (ushort)0x5A5A, memory[i]);
                }
            NativeMemory.Fill(memory, 160 * 2, 0x5A);
            FillU16.Fill(memory + 10, memory + 5, 7);
            for (var i = 0; i < 160; i++) Assert.Equal((ushort)0x5A5A, memory[i]);
        }
        finally { NativeMemory.Free(memory); }
    }

    [Fact]
    public unsafe void EveryRowIsAddedWithinItsBoundsAndTheCurrentRowOnlyWhenNotAmongThem()
    {
        fixed (byte* memory = new byte[0x200])
        {
            byte* ring = memory;
            var rows = (byte**)(memory + 0x40);
            var values = (long*)(memory + 0x80); // four rows of three words: 0x80, 0x98, 0xB0, 0xC8
            long* destination = (long*)(memory + 0xE0);
            byte* array = memory + 0x100; // its data pointer at +0, its count at +0xC
            *(long**)array = destination;
            *(int*)(array + 0x0C) = 3;
            *(byte**)(ring + 0x08) = (byte*)rows;
            *(int*)(ring + 0x20) = 3;
            for (var k = 0; k < 4; k++) rows[k] = memory + 0x60 + 8 * k; // each row an object whose first word points at its three values
            for (var k = 0; k < 4; k++) *(byte**)(memory + 0x60 + 8 * k) = (byte*)(values + 3 * k); // the fourth is the current row
            for (var i = 0; i < 12; i++) values[i] = 10 * (i + 1);
            void Reset(long a, long b, long c, byte* current)
            {
                destination[0] = a; destination[1] = b; destination[2] = c;
                *(byte**)(ring + 0x30) = current;
            }

            Reset(0, 0, 0, rows[3]);
            *(int*)(ring + 0x24) = 2; // the head
            ring[0x28] = 0; // not full
            RingBufAccum64.Accumulate(array, ring, false); // the two rows written
            Assert.Equal((50L, 70L, 90L), (destination[0], destination[1], destination[2]));

            Reset(5, 5, 5, rows[3]);
            RingBufAccum64.Accumulate(array, ring, true); // the current row is not among them: added as well
            Assert.Equal((155L, 185L, 215L), (destination[0], destination[1], destination[2]));

            Reset(0, 0, 0, rows[0]);
            RingBufAccum64.Accumulate(array, ring, true); // the current row is among them: not added twice
            Assert.Equal((50L, 70L, 90L), (destination[0], destination[1], destination[2]));

            *(int*)(ring + 0x24) = 1;
            ring[0x28] = 1; // full: the rows from the head round, so all three
            Reset(0, 0, 0, rows[2]);
            RingBufAccum64.Accumulate(array, ring, true);
            Assert.Equal((120L, 150L, 180L), (destination[0], destination[1], destination[2]));

            Reset(0, 0, 0, rows[3]);
            RingBufAccum64.Accumulate(array, ring, true); // full and the current row outside the ring: the three rows and it
            Assert.Equal((220L, 260L, 300L), (destination[0], destination[1], destination[2]));

            values[0] = 0x53E2D620FB40L - 5; // held at the bounds from either side
            values[4] = long.MinValue + 5; // in the row added last: the first row's own sum is held on its own
            *(int*)(ring + 0x24) = 2;
            ring[0x28] = 0;
            Reset(0, 0, 0, rows[3]);
            RingBufAccum64.Accumulate(array, ring, false);
            Assert.Equal((0x53E2D620FB40L, -0x53E2D620FB40L, 90L), (destination[0], destination[1], destination[2]));

            *(int*)(array + 0x0C) = 0;
            Reset(7, 7, 7, rows[3]);
            RingBufAccum64.Accumulate(array, ring, true);
            Assert.Equal((7L, 7L, 7L), (destination[0], destination[1], destination[2]));
            *(int*)(array + 0x0C) = 3;
            *(int*)(ring + 0x20) = 0;
            *(int*)(ring + 0x24) = 0;
            ring[0x28] = 0;
            Reset(1, 1, 1, rows[3]);
            RingBufAccum64.Accumulate(array, ring, true); // no capacity: only the current row
            Assert.Equal((101L, 111L, 121L), (destination[0], destination[1], destination[2]));
        }
    }

    [Fact]
    public unsafe void TheValueIsScaledAboutTheSeriesWhichIsRememberedWhileTheConstantsStand()
    {
        fixed (byte* memory = new byte[0xC0])
        {
            var table = (long*)(memory + 0x20); // the object's table: entries of 32 bytes, the scale at +0
            *(nint*)(memory + 0x10) = (nint)table;
            table[0] = 100000;
            table[4] = 50000;
            table[8] = -25000;
            byte* item = memory + 0xA0; // the index at +0, the value at +8
            const long floor = 0, step = 17, rate = 12345;
            var series = SupplyMath.Series(-100000, floor, step, rate);
            Assert.True(series > 0);
            static long Scale(byte* self, byte* item, int index, long value, long r = rate) { *(int*)item = index; *(long*)(item + 8) = value; return GaussMulLeaf.Scale(self, item, floor, step, r); }

            Assert.Equal(series, Scale(memory, item, 0, series)); // scaled by 1
            Assert.Equal(series + 100000, Scale(memory, item, 0, series + 100000));
            Assert.Equal(series + 50000, Scale(memory, item, 1, series + 100000)); // scaled by a half
            Assert.Equal(series - 25000, Scale(memory, item, 2, series + 100000)); // scaled by a negative quarter
            Assert.Equal(series - 50000, Scale(memory, item, 1, series - 100000)); // the value under the series, scaled by a half
            Assert.Equal(0, Scale(memory, item, 0, series - 2000000)); // below 0: nothing remains
            *(long*)(item + 8) = series;
            Assert.Equal(series, GaussMulLeaf.Scale(item, series, 100000)); // the leaf from the series alone
            var other = SupplyMath.Series(-100000, floor, step, rate + 1);
            Assert.NotEqual(series, other);
            Assert.Equal(other, Scale(memory, item, 0, other, rate + 1)); // another rate: the series worked out again
            Assert.Equal(series, Scale(memory, item, 0, series)); // and the first one still
        }
    }
}
