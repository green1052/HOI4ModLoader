using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The province's supply nodes on paper: the records from the countries' entries, the distances from the memo, the map or the lookup, and a growing list.</summary>
public unsafe class SupplyProvCollectTests
{
    private static readonly List<(int Province, uint Tag)> Asked = [];

    // A new instance per test: the lookups asked for start over.
    public SupplyProvCollectTests() => Asked.Clear();

    /// <summary>The lookup's stand-in: province 21 is 777 away, anything else beyond the greatest distance.</summary>
    [UnmanagedCallersOnly]
    private static long* Lookup(byte* system, long* result, int province, uint* tag, byte* map)
    {
        Asked.Add((province, *tag));
        *result = province == 21 ? 777 : SupplyMemo.Most;
        return result;
    }

    private static delegate* unmanaged<byte*, long*, int, uint*, byte*, long*> _lookup = &Lookup;

    /// <summary>A world: the collecting system, the province (owned by the tag 7), the supply system of two countries (the country 1's entries), a memo map with the province 20 in it, and the tag table (the tag 1 is the country 1).</summary>
    private struct World
    {
        internal byte* Self, Province, System, Map;
        internal uint* Table;
        internal byte** Entries;

        internal static World Make()
        {
            var world = new World();
            world.Self = (byte*)NativeMemory.AllocZeroed(0x230);
            var tags = (uint*)NativeMemory.AllocZeroed(2 * sizeof(uint));
            tags[0] = 1; tags[1] = 0;
            *(uint**)(world.Self + 0xE8) = tags;
            *(int*)(world.Self + 0xF4) = 2;
            *(byte**)(world.Self + 0x218) = (byte*)NativeMemory.AllocZeroed(24 * 4);
            *(int*)(world.Self + 0x220) = 4;
            world.Province = (byte*)NativeMemory.AllocZeroed(0x80);
            var owner = (byte*)NativeMemory.AllocZeroed(0x10);
            *(int*)(owner + 8) = 7;
            *(byte**)(world.Province + 0x78) = owner;
            world.System = (byte*)NativeMemory.AllocZeroed(0x320 * 2);
            world.Entries = (byte**)NativeMemory.AllocZeroed(16 * 4);
            *(byte**)(world.System + 0x320 + 0x1B8) = (byte*)world.Entries;
            *(int*)(world.System + 0x320 + 0x1C4) = 2;
            world.Map = (byte*)NativeMemory.AllocZeroed(0x18);
            var buckets = (byte*)NativeMemory.AllocZeroed(0x18 * 4);
            buckets[4] = 1;
            *(int*)(buckets + 8) = 20;
            *(long*)(buckets + 16) = 555;
            *(byte**)(world.Map + 8) = buckets;
            *(int*)(world.Map + 0x14) = 0;
            world.Table = (uint*)NativeMemory.AllocZeroed(2 * sizeof(uint));
            world.Table[1] = 1;
            return world;
        }
    }

    private readonly record struct Record(long Key, nint Node, long Distance);

    /// <summary>A node of the province, disabled or not.</summary>
    private static byte* Node(int province, byte disabled = 0)
    {
        var node = (byte*)NativeMemory.AllocZeroed(0x20);
        *(int*)(node + 0x18) = province;
        node[0x1E] = disabled;
        return node;
    }

    private static void Entry(byte** entries, int index, long key, byte* node)
    {
        ((long*)entries)[index * 2] = key;
        entries[index * 2 + 1] = node;
    }

    /// <summary>The records of the list: their key, node and distance.</summary>
    private static List<Record> Records(byte* self)
    {
        var list = *(byte**)(self + 0x218);
        var records = new List<Record>();
        for (var i = 0; i < *(int*)(self + 0x224); i++)
            records.Add(new Record(*(long*)(list + i * 24), (nint)(*(byte**)(list + i * 24 + 8)), *(long*)(list + i * 24 + 16)));
        return records;
    }

    private static void Collect(ref World world)
    {
        var system = world.System;
        SupplyProvCollect.Collect(world.Self, world.Province, &system, world.Map, _lookup, world.Table);
    }

    [Fact]
    public void TheEntriesBecomeRecordsWithTheMemoMapOrTheLookup()
    {
        var world = World.Make();
        Entry(world.Entries, 0, 11, Node(20));
        Entry(world.Entries, 1, 12, Node(21));
        Collect(ref world);
        // The country 1's two entries: the first from the map's bucket, the second from the lookup with the province's own tag; the country 0 has none.
        Assert.Equal([new Record(11, (nint)world.Entries[1], 555), new Record(12, (nint)world.Entries[3], 777)], Records(world.Self));
        Assert.Equal([(21, 7u)], Asked);
    }

    [Fact]
    public void DisabledNodesAndTheGreatestDistanceAreLeftOut()
    {
        var world = World.Make();
        Entry(world.Entries, 0, 11, Node(22));
        Entry(world.Entries, 1, 12, Node(20, 1));
        Collect(ref world);
        Assert.Empty(Records(world.Self));
        Assert.Equal([(22, 7u)], Asked);                                                 // the disabled node is never asked for
    }

    [Fact]
    public void TheSentinelInTheMapIsAskedForAndTheThreadMemoAnswersFirst()
    {
        var world = World.Make();
        Entry(world.Entries, 0, 11, Node(20));
        Entry(world.Entries, 1, 12, Node(21));
        *(long*)(*(byte**)(world.Map + 8) + 16) = SupplyMemo.Sentinel;
        Collect(ref world);
        Assert.Equal([new Record(12, (nint)world.Entries[3], 777)], Records(world.Self));
        Assert.Equal([(20, 7u), (21, 7u)], Asked);
        Asked.Clear();
        // With the thread's memo bound to the map and holding the province 20, the map and the lookup are not asked.
        var thread = new SupplyMemo.Memo();
        SupplyMemo.Memo.Thread = thread;
        try
        {
            Assert.True(thread.Enter(32768));
            Assert.True(thread.TryLookup(world.Map, 20, out var place));
            thread.Value(place) = 556;
            *(int*)(world.Self + 0x224) = 0;
            Collect(ref world);
            Assert.Equal([new Record(11, (nint)world.Entries[1], 556), new Record(12, (nint)world.Entries[3], 777)], Records(world.Self));
            Assert.Equal([(21, 7u)], Asked);
        }
        finally { thread.Leave(); SupplyMemo.Memo.Thread = null; }
    }

    [Fact]
    public void WithoutTagsNothingIsCollected()
    {
        var world = World.Make();
        Entry(world.Entries, 0, 11, Node(20));
        *(int*)(world.Self + 0xF4) = 0;
        Collect(ref world);
        Assert.Empty(Records(world.Self));
        Assert.Empty(Asked);
    }

    private static readonly List<(ulong Bytes, ulong Alignment)> Allocated = [];
    private static readonly List<nint> Freed = [];

    [UnmanagedCallersOnly] private static byte* Allocate(byte* allocator, nuint bytes, nuint alignment) { Allocated.Add((bytes, alignment)); return (byte*)NativeMemory.AllocZeroed(bytes); }
    [UnmanagedCallersOnly] private static void Free(byte* allocator, byte* pointer) => Freed.Add((nint)pointer);

    [Fact]
    public void AFullListGrowsThroughItsAllocator()
    {
        var world = World.Make();
        var entry = (byte*)NativeMemory.AllocZeroed(16);
        *(long*)entry = 0x1122334455667788;
        *(byte**)(entry + 8) = (byte*)0x1234;
        var list = *(byte**)(world.Self + 0x218);
        SupplyProvCollect.Push(world.Self, entry, 5);
        SupplyProvCollect.Push(world.Self, entry, 6);
        Assert.Equal(2, *(int*)(world.Self + 0x224));                                   // within its room: the record at the end
        Assert.Equal(new Record(0x1122334455667788, 0x1234, 5), Records(world.Self)[0]);

        // Full: 1.5 times the capacity of 2 is 3, the old two records move over and the old array is given back.
        var vtable = (nint*)NativeMemory.AllocZeroed((nuint)(3 * sizeof(nint)));
        vtable[1] = (nint)(delegate* unmanaged<byte*, nuint, nuint, byte*>)&Allocate;
        vtable[2] = (nint)(delegate* unmanaged<byte*, byte*, void>)&Free;
        var allocator = (byte*)NativeMemory.AllocZeroed(8);
        *(nint*)allocator = (nint)vtable;
        *(byte**)(world.Self + 0x228) = allocator;
        *(int*)(world.Self + 0x220) = 2;
        Allocated.Clear(); Freed.Clear();
        SupplyProvCollect.Push(world.Self, entry, 7);
        Assert.Equal([(72uL, 8uL)], Allocated);
        Assert.Equal([(nint)list], Freed);
        Assert.Equal(3, *(int*)(world.Self + 0x220));
        Assert.Equal([new Record(0x1122334455667788, 0x1234, 5), new Record(0x1122334455667788, 0x1234, 6), new Record(0x1122334455667788, 0x1234, 7)], Records(world.Self));
    }
}
