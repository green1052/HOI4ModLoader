using System.Runtime.Intrinsics;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The heaps' sift on paper: the sift that moves the children up leaves in every heap what the game's own sift-down,
/// which swaps at every level, leaves; and the orders are the game comparators' branches.
/// </summary>
public unsafe class HeapSiftTests
{
    private static readonly Random Random = new(20261228);

    /// <summary>
    /// The game's sift-down as it is written, for a 32-byte heap: at every level the entry is swapped with the child
    /// that comes out first. The supply heaps' order is used, unless <paramref name="pathfinder"/> is set.
    /// </summary>
    private static void Game32(byte* entries, int size, int index, bool flagFirst, bool pathfinder)
    {
        bool First(byte* a, byte* b) => pathfinder ? PathfinderComparator(a, b) : SupplyComparator(a, b, flagFirst);
        var left = index * 2 + 1;
        if (left >= size) return;
        var hole = index;
        while (left + 1 < size)
        {
            if (First(entries + 32 * hole, entries + 32 * left) && First(entries + 32 * hole, entries + 32 * (left + 1))) return;
            var best = First(entries + 32 * left, entries + 32 * (left + 1)) ? left : left + 1;
            Swap32(entries + 32 * hole, entries + 32 * best);
            hole = best;
            left = hole * 2 + 1;
        }
        if (left < size)
        {
            if (First(entries + 32 * hole, entries + 32 * left)) return;
            Swap32(entries + 32 * hole, entries + 32 * left);
        }
    }

    /// <summary>The game's sift-down of the eight-byte heap as it is written: it stops when the entry's key is below both children's.</summary>
    private static void Game8(ulong* entries, int size, int index)
    {
        var left = index * 2 + 1;
        if (left >= size) return;
        var hole = index;
        while (left + 1 < size)
        {
            if ((uint)entries[hole] < (uint)entries[left] && (uint)entries[hole] < (uint)entries[left + 1]) return;
            var best = (uint)entries[left] < (uint)entries[left + 1] ? left : left + 1;
            (entries[hole], entries[best]) = (entries[best], entries[hole]);
            hole = best;
            left = hole * 2 + 1;
        }
        if (left < size && (uint)entries[hole] >= (uint)entries[left]) (entries[hole], entries[left]) = (entries[left], entries[hole]);
    }

    /// <summary>Copies 32 bytes, as the heaps'' entries are moved.</summary>
    private static void Copy32(byte* to, byte* from)
    {
        Vector128.StoreUnsafe(Vector128.LoadUnsafe(ref from[0]), ref to[0]);
        Vector128.StoreUnsafe(Vector128.LoadUnsafe(ref from[16]), ref to[16]);
    }

    private static void Swap32(byte* a, byte* b)
    {
        var first = Vector128.LoadUnsafe(ref a[0]);
        var second = Vector128.LoadUnsafe(ref a[16]);
        Vector128.StoreUnsafe(Vector128.LoadUnsafe(ref b[0]), ref a[0]);
        Vector128.StoreUnsafe(Vector128.LoadUnsafe(ref b[16]), ref a[16]);
        Vector128.StoreUnsafe(first, ref b[0]);
        Vector128.StoreUnsafe(second, ref b[16]);
    }

    /// <summary>
    /// The supply comparator's branches as the game wrote them (the first entry in r8, the second in rdx): 1 when the
    /// first comes out first. Each key is a compare that goes on to the next when equal, and otherwise answers with a
    /// bit of both. The two heaps differ only in where the int64 at 0 is compared.
    /// </summary>
    private static bool SupplyComparator(byte* first, byte* second, bool flagFirst)
    {
        var cl = (byte)(second[0x1E] & 1);
        var al = (byte)(first[0x1E] & 1);
        if (al != cl) return ((al ^ 1) & cl) != 0;
        var eax = second[0x1D];
        var r9 = first[0x1D];
        if (flagFirst)
        {
            var r10 = (byte)(eax >> 7);
            cl = (byte)(r9 >> 7);
            if (cl != r10) return ((cl ^ 1) & r10) != 0;
            if (*(long*)first != *(long*)second) return *(long*)first > *(long*)second;
        }
        else
        {
            if (*(long*)first != *(long*)second) return *(long*)first > *(long*)second;
            // here r9 holds the second entry and cl the first
            var r9b = (byte)(eax >> 7);
            cl = (byte)(r9 >> 7);
            if (cl != r9b) return ((cl ^ 1) & r9b) != 0;
        }
        al = (byte)((eax >> 5) & 1);
        r9 = (byte)((r9 >> 5) & 1);
        if (r9 != al) return ((al ^ 1) & r9) != 0;
        if (*(long*)(first + 8) != *(long*)(second + 8)) return *(long*)(first + 8) < *(long*)(second + 8);
        if (first[0x1C] != second[0x1C]) return first[0x1C] < second[0x1C];
        return *(ushort*)(first + 0x18) < *(ushort*)(second + 0x18);
    }

    /// <summary>The pathfinder comparator's branches as the game wrote them: 1 when the first entry is the greater.</summary>
    private static bool PathfinderComparator(byte* first, byte* second)
    {
        if (*(long*)first != *(long*)second) return *(long*)first > *(long*)second;
        var al = (byte)((second[0x19] >> 2) & 1);
        var r8 = (byte)((first[0x19] >> 2) & 1);
        if (r8 != al) return ((al ^ 1) & r8) != 0;
        if (*(ushort*)(first + 0x16) != *(ushort*)(second + 0x16)) return *(ushort*)(first + 0x16) < *(ushort*)(second + 0x16);
        return *(ushort*)(first + 0x10) < *(ushort*)(second + 0x10);
    }

    /// <summary>A supply entry whose keys come from a small set, so that ties are met.</summary>
    private static void SupplyEntry(byte* entry)
    {
        Random.NextBytes(new Span<byte>(entry, 32));
        *(long*)entry = Pick(0L, 5L, -5L, long.MinValue, long.MaxValue, 1L << 40);
        *(long*)(entry + 8) = Pick(0L, 7L, -7L, long.MinValue, long.MaxValue, -(1L << 40));
        entry[0x1E] = Pick((byte)0, (byte)1, (byte)2, (byte)3, (byte)0xFF);
        entry[0x1D] = Pick((byte)0, (byte)0x20, (byte)0x80, (byte)0xA0, (byte)0xFF, (byte)0x5F);
        entry[0x1C] = Pick((byte)0, (byte)1, (byte)2, (byte)200);
        *(ushort*)(entry + 0x18) = Pick((ushort)0, (ushort)1, (ushort)2, ushort.MaxValue);
    }

    private static T Pick<T>(params T[] values) => values[Random.Next(values.Length)];

    [Fact]
    public void TheSupplyOrderIsWhatTheComparatorsBranchesSay()
    {
        var p = stackalloc byte[32];
        var q = stackalloc byte[32];
        for (var i = 0; i < 100000; i++)
        {
            SupplyEntry(p);
            SupplyEntry(q);
            Assert.Equal(SupplyComparator(p, q, true), HeapSift.SupplyFirst(p, q, true));
            Assert.Equal(SupplyComparator(p, q, false), HeapSift.SupplyFirst(p, q, false));
        }
    }

    [Fact]
    public void ThePathfinderOrderIsWhatTheComparatorsBranchesSay()
    {
        var p = stackalloc byte[32];
        var q = stackalloc byte[32];
        for (var i = 0; i < 100000; i++)
        {
            Random.NextBytes(new Span<byte>(p, 32));
            Random.NextBytes(new Span<byte>(q, 32));
            *(long*)p = Pick(0L, 100L, -100L, long.MinValue, long.MaxValue);
            *(long*)q = Pick(0L, 100L, -100L, long.MinValue, long.MaxValue);
            p[0x19] = Pick((byte)0, (byte)4, (byte)7, (byte)0xFF);
            q[0x19] = Pick((byte)0, (byte)4, (byte)7, (byte)0xFF);
            *(ushort*)(p + 0x16) = Pick((ushort)0, (ushort)1, ushort.MaxValue);
            *(ushort*)(q + 0x16) = Pick((ushort)0, (ushort)1, ushort.MaxValue);
            Assert.Equal(PathfinderComparator(p, q), HeapSift.Greater(p, q));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASupplyHeapIsWhatTheGamesSiftLeaves(bool flagFirst)
    {
        byte[] game = new byte[32 * 70], ours = new byte[32 * 70];
        for (var round = 0; round < 500; round++)
        {
            var size = 1 + Random.Next(70);
            fixed (byte* g = game, o = ours)
            {
                for (var i = 0; i < size; i++)
                {
                    SupplyEntry(g + 32 * i);
                    Copy32(o + 32 * i, g + 32 * i);
                }
                var index = Random.Next(size);
                Game32(g, size, index, flagFirst, false);
                HeapSift.Supply(o, size, index, flagFirst);
                Assert.Equal(game.AsSpan(0, 32 * size), ours.AsSpan(0, 32 * size));
            }
        }
    }

    [Fact]
    public void AnEightByteHeapIsWhatTheGamesSiftLeaves()
    {
        ulong[] game = new ulong[70], ours = new ulong[70];
        for (var round = 0; round < 500; round++)
        {
            var size = 1 + Random.Next(70);
            for (var i = 0; i < size; i++)
            {
                // keys from a small set, so that the unsigned order and the ties are met; the high half is carried along
                game[i] = Pick(0UL, 1UL, 0x7FFFFFFFUL, 0x80000000UL, 0xFFFFFFFFUL, 2UL) | (ulong)Random.Next() << 32;
                ours[i] = game[i];
            }
            var index = Random.Next(size);
            fixed (ulong* g = game, o = ours)
            {
                Game8(g, size, index);
                HeapSift.Eight(o, size, index);
            }
            Assert.Equal(game.AsSpan(0, size), ours.AsSpan(0, size));
        }
    }

    [Fact]
    public void APathfinderHeapIsWhatTheGamesSiftLeaves()
    {
        byte[] game = new byte[32 * 70], ours = new byte[32 * 70];
        for (var round = 0; round < 500; round++)
        {
            var size = 1 + Random.Next(70);
            fixed (byte* g = game, o = ours)
            {
                for (var i = 0; i < size; i++)
                {
                    Random.NextBytes(new Span<byte>(g + 32 * i, 32));
                    *(long*)(g + 32 * i) = Pick(0L, 100000L, 50000L, long.MinValue, long.MaxValue, -1L);
                    g[32 * i + 0x19] = Pick((byte)0, (byte)4, (byte)0xFC);
                    *(ushort*)(g + 32 * i + 0x16) = Pick((ushort)0, (ushort)1, ushort.MaxValue);
                    *(ushort*)(g + 32 * i + 0x10) = Pick((ushort)0, (ushort)3, ushort.MaxValue);
                    Copy32(o + 32 * i, g + 32 * i);
                }
                var index = Random.Next(size);
                Game32(g, size, index, true, true);
                HeapSift.Pathfinder(o, size, index);
                Assert.Equal(game.AsSpan(0, 32 * size), ours.AsSpan(0, 32 * size));
            }
        }
    }

    [Fact]
    public void AnEntryWithoutChildrenStaysAndOneAtTheTopGoesToTheBottom()
    {
        var bytes = stackalloc byte[128];
        for (var i = 0; i < 4; i++) *(long*)(bytes + 32 * i) = i + 1; // costs 1, 2, 3, 4
        HeapSift.Pathfinder(bytes, 4, 3);
        Assert.Equal(4L, *(long*)(bytes + 96));
        HeapSift.Pathfinder(bytes, 4, 0);
        // The greater child, 3, moves up; then the entry is greater than nothing below and takes that child's place.
        Assert.Equal(3L, *(long*)bytes);
        Assert.Equal(2L, *(long*)(bytes + 32));
        Assert.Equal(1L, *(long*)(bytes + 64));
        Assert.Equal(4L, *(long*)(bytes + 96));

        var eight = stackalloc ulong[4];
        ulong[] keys = [8, 5, 6, 1];
        for (var i = 0; i < 4; i++) eight[i] = (ulong)(i + 1) << 32 | keys[i]; // the high half is carried along
        HeapSift.Eight(eight, 4, 0);
        // The smaller child, 5, moves up; then the entry is not below the leaf and takes its place.
        Assert.Equal(new[] { 2UL << 32 | 5UL, 4UL << 32 | 1UL, 3UL << 32 | 6UL, 1UL << 32 | 8UL }, new[] { eight[0], eight[1], eight[2], eight[3] });
    }
}
