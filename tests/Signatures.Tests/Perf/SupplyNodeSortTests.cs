using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The supply nodes' sorts on paper: both lists come out as a stable sort by their keys gives them, for every size the game's sorts tell apart.</summary>
public unsafe class SupplyNodeSortTests
{
    private readonly record struct Record(uint Country, uint F0, uint F4, ulong Id);

    /// <summary>A record's bytes: f0, f4 at 0 and 4, the id at 8, the tag at 0x10.</summary>
    private static void Put(byte* at, Record record, uint tag)
    {
        *(uint*)at = record.F0;
        *(uint*)(at + 4) = record.F4;
        *(ulong*)(at + 8) = record.Id;
        *(uint*)(at + 0x10) = tag;
    }

    private static Record Read(byte* at) => new(0, *(uint*)at, *(uint*)(at + 4), *(ulong*)(at + 8));

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(40)]
    [InlineData(100)]
    [InlineData(257)]
    public void TheRecordsComeOutStablyByCountryThenTwoInts(int count)
    {
        var random = new Random(count);
        // The tag table: the tags 1..6 are the countries 3, 1, 1, 0, 2, 3; the tag 0 is the country 0.
        uint[] table = [99, 3, 1, 1, 0, 2, 3];
        var records = (byte*)NativeMemory.AllocZeroed((nuint)count * 24);
        var model = new List<(Record, uint)>();
        for (var i = 0; i < count; i++)
        {
            var tag = (uint)random.Next(0, 7);
            var record = new Record(tag != 0 ? table[tag] : 0, (uint)random.Next(0, 3) << 30, (uint)random.Next(0, 3) << 30 | (uint)random.Next(0, 5), (ulong)i);
            Put(records + i * 24L, record, tag);
            model.Add((record, tag));
        }
        fixed (uint* tags = table)
            SupplyNodeSort.Sort24(records, count, tags);
        // A stable sort by the country, then f0, then f4 (all unsigned): the ids in that order.
        var expected = model.OrderBy(m => m.Item1.Country).ThenBy(m => m.Item1.F0).ThenBy(m => m.Item1.F4).Select(m => m.Item1.Id).ToArray();
        Assert.Equal(expected, Enumerable.Range(0, count).Select(i => Read(records + i * 24L).Id).ToArray());
        Assert.Equal(model.Select(m => m.Item2).OrderBy(t => t), Enumerable.Range(0, count).Select(i => *(uint*)(records + i * 24L + 0x10)).OrderBy(t => t)); // the records moved whole
    }

    [Fact]
    public void SortedRecordsAreLeftAsTheyAre()
    {
        uint[] table = [0, 0, 1];
        var records = (byte*)NativeMemory.AllocZeroed(40 * 24);
        for (var i = 0; i < 40; i++) Put(records + i * 24L, new Record((uint)(i / 20), (uint)i, 7, (ulong)i), i < 20 ? 1u : 2u);
        fixed (uint* tags = table) SupplyNodeSort.Sort24(records, 40, tags);
        Assert.Equal(Enumerable.Range(0, 40).Select(i => (ulong)i), Enumerable.Range(0, 40).Select(i => Read(records + i * 24L).Id).ToArray());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(64)]
    [InlineData(200)]
    public void TheEntriesComeOutStablyByTheirShortsThenTheirValue(int count)
    {
        var random = new Random(count + 1000);
        var entries = (byte*)NativeMemory.AllocZeroed((nuint)count * 16);
        var model = new List<(int Key, long Value, uint Id)>();
        for (var i = 0; i < count; i++)
        {
            var at = entries + i * 16L;
            *(ushort*)at = (ushort)random.Next(0, 3);
            *(ushort*)(at + 2) = (ushort)random.Next(0, 3);
            *(uint*)(at + 4) = (uint)i;
            *(long*)(at + 8) = random.Next(-2, 2) * 1_000_000_000L;
            model.Add(((((ushort*)at)[0] << 16) | ((ushort*)at)[1], *(long*)(at + 8), (uint)i));
        }
        SupplyNodeSort.Sort16(entries, count);
        var expected = model.OrderBy(m => m.Key).ThenBy(m => m.Value).Select(m => m.Id).ToArray();
        Assert.Equal(expected, Enumerable.Range(0, count).Select(i => *(uint*)(entries + i * 16L + 4)).ToArray());
    }

    [Fact]
    public void ASingleItemNeedsNoSortAndTheKeysCompareAsTheGameDoes()
    {
        var one = (byte*)NativeMemory.AllocZeroed(16);
        *(long*)(one + 8) = -5;
        SupplyNodeSort.Sort16(one, 1);
        Assert.Equal(-5L, *(long*)(one + 8));
        var a = stackalloc byte[16];
        var b = stackalloc byte[16];
        *(ushort*)a = 0xFFFF; *(ushort*)(a + 2) = 0;                    // the first short decides first, unsigned
        *(ushort*)b = 0; *(ushort*)(b + 2) = 0xFFFF;
        Assert.False(SupplyNodeSort.Less16(a, b));
        Assert.True(SupplyNodeSort.Less16(b, a));
        *(ushort*)a = 5; *(ushort*)(a + 2) = 7; *(ushort*)b = 5; *(ushort*)(b + 2) = 7;
        *(long*)(a + 8) = -1; *(long*)(b + 8) = 1;                       // then the int64, signed
        Assert.True(SupplyNodeSort.Less16(a, b));
        *(long*)(a + 8) = 1; *(long*)(b + 8) = -1;
        Assert.False(SupplyNodeSort.Less16(a, b));
    }
}
