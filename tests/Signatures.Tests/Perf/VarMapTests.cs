using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Signatures.Tests.Perf;

/// <summary>
/// The variable map on paper: its hash, and how a name is looked up in a map made for the test (in the bucket, in a
/// heap buffer, missing), through Find, HasVar and GetVar; the shape of GetVar through a native function.
/// </summary>
public unsafe class VarMapTests
{
    [Function(CallingConventions.Microsoft)] internal delegate nint GetFn(nint a, nint b, nint c, long d);
    // a + b + c + d, in machine code.
    private static readonly byte[] Sum = [0x48, 0x8B, 0xC1, 0x48, 0x03, 0xC2, 0x49, 0x03, 0xC0, 0x49, 0x03, 0xC1, 0xC3];

    [Theory]
    [InlineData("", 0x811C9DC5u)]
    [InlineData("a", 0xE40C292Cu)]
    [InlineData("hello", 0x4F9F2CABu)]
    [InlineData("foobar", 0xBF9CF968u)]
    public void ANameIsHashedWithFnv1a(string name, uint expected)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(name);
        fixed (byte* at = bytes) Assert.Equal(expected, VarMap.Hash(at, bytes.Length));
    }

    // ---- a map made for the test ----

    // A variable map with its hash map at +0x10: Find takes the hash map, HasVar and GetVar the variable map.
    private sealed class Map : IDisposable
    {
        internal readonly nint Object = (nint)NativeMemory.AllocZeroed((nuint)0x30);
        private readonly nint _buckets = (nint)NativeMemory.AllocZeroed((nuint)(0x30 * VarMap.Bucket));
        private readonly List<nint> _heap = [];

        internal Map()
        {
            *(nint*)(Object + VarMap.MapAt + 8) = _buckets;
            *(int*)(Object + VarMap.MapAt + 0x14) = 7;
            foreach (var (name, value) in new[] { ("a", 1L), ("hello", 2L), ("averylongvariablename", 3L), ("", 4L), ("help", 5L) })
            {
                var bytes = System.Text.Encoding.ASCII.GetBytes(name);
                fixed (byte* at = bytes)
                {
                    // As the game places one: from its place on, the first empty bucket, as far from its place as it walked.
                    var place = (int)(VarMap.Hash(at, bytes.Length) & 7);
                    var psl = 1;
                    while (*(byte*)(_buckets + place * VarMap.Bucket + 4) != 0) { place++; psl++; }
                    var bucket = _buckets + place * VarMap.Bucket;
                    *(uint*)bucket = VarMap.Hash(at, bytes.Length);
                    *(byte*)(bucket + 4) = (byte)psl;
                    *(ulong*)(bucket + VarMap.NameLength) = (ulong)bytes.Length;
                    if (bytes.Length > 15)
                    {
                        var heap = (nint)NativeMemory.Alloc((nuint)bytes.Length);
                        _heap.Add(heap);
                        new ReadOnlySpan<byte>(at, bytes.Length).CopyTo(new Span<byte>((void*)heap, bytes.Length));
                        *(nint*)(bucket + 8) = heap;
                        *(ulong*)(bucket + VarMap.NameCapacity) = (ulong)bytes.Length;
                    }
                    else new ReadOnlySpan<byte>(at, bytes.Length).CopyTo(new Span<byte>((void*)(bucket + 8), bytes.Length));
                    *(long*)(bucket + VarMap.Value) = value;
                    *(byte*)(Object + VarMap.MapAt + 0x18) = (byte)Math.Max(psl, *(byte*)(Object + VarMap.MapAt + 0x18));
                }
            }
            // The end's bucket, after the longest drift: its probe length is 0xFF.
            var end = (int)(*(byte*)(Object + VarMap.MapAt + 0x18) + 1 + 7);
            *(byte*)(_buckets + end * VarMap.Bucket + 4) = 0xFF;
            *(int*)(Object + VarMap.MapAt + 0x10) = 5;
        }

        internal static uint Hash(string name)
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(name);
            fixed (byte* at = bytes) return VarMap.Hash(at, bytes.Length);
        }

        internal static nint Key(string name)
        {
            var key = (nint)NativeMemory.AllocZeroed((nuint)16);
            var bytes = System.Text.Encoding.ASCII.GetBytes(name);
            var text = (nint)NativeMemory.AllocZeroed((nuint)(bytes.Length + 1));
            bytes.CopyTo(new Span<byte>((void*)text, bytes.Length));
            *(nint*)key = text;
            *(ulong*)(key + 8) = (ulong)bytes.Length;
            return key;
        }

        public void Dispose()
        {
            NativeMemory.Free((void*)Object);
            NativeMemory.Free((void*)_buckets);
            foreach (var p in _heap) NativeMemory.Free((void*)p);
        }
    }

    private static nint BucketOf(Map map, string name)
    {
        for (var i = 0; i < 8; i++)
        {
            var bucket = *(nint*)(map.Object + VarMap.MapAt + 8) + ((int)(Map.Hash(name) & 7) + i) * VarMap.Bucket;
            var length = (int)*(ulong*)(bucket + VarMap.NameLength);
            if (length != name.Length || *(byte*)(bucket + 4) == 0) continue;
            var at = *(ulong*)(bucket + VarMap.NameCapacity) > 15 ? *(nint*)(bucket + 8) : bucket + 8;
            if (System.Text.Encoding.ASCII.GetString((byte*)at, length) == name) return bucket;
        }
        return 0;
    }

    [Fact]
    public void EveryNameOfTheMapIsFoundByFindHasAndGet()
    {
        using var map = new Map();
        nint found = 0;
        foreach (var (name, value) in new[] { ("a", 1L), ("hello", 2L), ("averylongvariablename", 3L), ("", 4L), ("help", 5L) })
        {
            var key = Map.Key(name);
            try
            {
                var bucket = BucketOf(map, name);
                Assert.NotEqual(0, bucket);
                Assert.Equal((nint)(&found), VarMap.Find(map.Object + VarMap.MapAt, (nint)(&found), key));
                Assert.Equal(bucket, found);
                Assert.Equal((byte)1, VarMap.Has(map.Object, key));
                Assert.Equal((nint)(&found), VarMap.Get(map.Object, (nint)(&found), key, 99));
                Assert.Equal(value, *(long*)(&found));
            }
            finally { NativeMemory.Free((void*)*(nint*)key); NativeMemory.Free((void*)key); }
        }
    }

    [Theory]
    [InlineData("b")]              // hashes to a place whose walk ends
    [InlineData("hellp")]          // the same length as one that is there, other bytes
    [InlineData("he")]             // a prefix of one that is there
    [InlineData("averylongvariablenam")]  // one byte short of the long one, the same first 15
    [InlineData("averylongvariablenamex")]
    public void ANameThatIsNotThereEndsTheWalk(string name)
    {
        using var map = new Map();
        var key = Map.Key(name);
        try
        {
            Assert.Equal(0, BucketOf(map, name)); // the map does not hold it, whatever its place
            nint found = 0;
            Assert.Equal((nint)(&found), VarMap.Find(map.Object + VarMap.MapAt, (nint)(&found), key));
            Assert.Equal(VarMap.End(map.Object + VarMap.MapAt), found);
            Assert.Equal(0xFF, *(byte*)(found + 4)); // the end's bucket
            Assert.Equal((byte)0, VarMap.Has(map.Object, key));
            Assert.Equal((nint)(&found), VarMap.Get(map.Object, (nint)(&found), key, -7));
            Assert.Equal(-7L, *(long*)(&found));
        }
        finally { NativeMemory.Free((void*)*(nint*)key); NativeMemory.Free((void*)key); }
    }

    [Fact]
    public void TheEndIsAfterTheLongestDriftAndAnEmptyMapHasNothing()
    {
        using var map = new Map();
        var buckets = *(nint*)(map.Object + VarMap.MapAt + 8);
        Assert.Equal(buckets + ((int)*(byte*)(map.Object + VarMap.MapAt + 0x18) + 1 + 7) * VarMap.Bucket, VarMap.End(map.Object + VarMap.MapAt));

        var empty = (nint)NativeMemory.AllocZeroed((nuint)0x30);
        var key = Map.Key("a");
        try
        {
            *(int*)(empty + VarMap.MapAt + 0x14) = -1; // no buckets, and a mask of -1
            Assert.Equal(0, VarMap.Probe(empty + VarMap.MapAt, (byte*)*(nint*)key, 1, VarMap.Basis));
            Assert.Equal((byte)0, VarMap.Has(empty, key));
            nint found = 0;
            Assert.Equal((nint)(&found), VarMap.Get(empty, (nint)(&found), key, 42));
            Assert.Equal(42L, *(long*)(&found));
            *(nint*)(empty + VarMap.MapAt + 8) = buckets; // buckets, but still a mask of -1
            Assert.Equal(0, VarMap.Probe(empty + VarMap.MapAt, (byte*)*(nint*)key, 1, VarMap.Basis));
        }
        finally { NativeMemory.Free((void*)empty); NativeMemory.Free((void*)*(nint*)key); NativeMemory.Free((void*)key); }
    }

    [Fact]
    public void TwoPointersAPointerAndALongPassThroughAHook()
    {
        var code = Kernel.Executable(Sum);
        Assert.NotEqual(0, code);
        var call = (delegate* unmanaged<nint, nint, nint, long, nint>)code;
        Assert.Equal((nint)60, call(10, 20, 7, 23));
        IHook<GetFn>? hook = null;
        hook = Reloaded.Hooks.ReloadedHooks.Instance.CreateHook<GetFn>((a, b, c, d) => hook!.OriginalFunction(a, b, c, d) + 1, code);
        hook.Activate();
        Assert.Equal((nint)61, call(10, 20, 7, 23));
        hook.Disable();
        Assert.Equal((nint)60, call(10, 20, 7, 23));
    }

    // ---- the write side ----

    // The game's TryEmplace, as far as a miss needs it: the result gets the map's buckets as the new bucket and "inserted".
    private static readonly byte[] Emplace = [0x48, 0x8B, 0x41, 0x08, 0x48, 0x89, 0x02, 0xC6, 0x42, 0x08, 0x01, 0x48, 0x8B, 0xC2, 0xC3];
    // The game's InsertOrGet, as far as a miss without the emplace's hook needs it: 0x1234.
    private static readonly byte[] GetOrInsert = [0x48, 0xC7, 0xC0, 0x34, 0x12, 0x00, 0x00, 0xC3];

    private static VarMap.TempVars Temporary(Map map) => new()
    {
        Map = map.Object, Buckets = *(nint*)(map.Object + VarMap.MapAt + 8), Mask = *(int*)(map.Object + VarMap.MapAt + 0x14), MaxPsl = *(byte*)(map.Object + VarMap.MapAt + 0x18),
    };

    [Fact]
    public unsafe void ANameThatIsThereIsFoundByTheWritesWithoutTheGame()
    {
        using var map = new Map();
        VarMap._tryEmplace = null;
        var key = Map.Key("averylongvariablename");
        try
        {
            var bucket = BucketOf(map, "averylongvariablename");
            byte* room = stackalloc byte[16];
            new Span<byte>(room, 16).Fill(0xEE);
            Assert.Equal((nint)room, VarMap.TryEmplace(map.Object + VarMap.MapAt, (nint)room, Map.Hash("averylongvariablename"), key, 0));
            Assert.Equal(bucket, *(nint*)room);
            Assert.Equal((byte)0, room[8]);
            Assert.Equal(bucket + VarMap.Value, VarMap.InsertOrGet(map.Object, key, 99));
            Assert.Equal(3L, *(long*)VarMap.InsertOrGet(map.Object, key, 99));
        }
        finally { NativeMemory.Free((void*)*(nint*)key); NativeMemory.Free((void*)key); }
    }

    [Fact]
    public void AMissGoesToTheGamesEmplaceAndItsPlaceIsNotedForTheTemporaryMap()
    {
        using var map = new Map();
        var key = Map.Key("zzz");
        var emplace = Reloaded.Hooks.ReloadedHooks.Instance.CreateHook<VarMap.TryEmplaceFn>(VarMap.TryEmplace, Kernel.Executable(Emplace));
        var insert = Reloaded.Hooks.ReloadedHooks.Instance.CreateHook<VarMap.InsertOrGetFn>(VarMap.InsertOrGet, Kernel.Executable(GetOrInsert));
        emplace.Activate();
        insert.Activate();
        try
        {
            VarMap._tryEmplace = emplace;
            VarMap._insertOrGet = insert;
            VarMap.Temp = null;
            byte* room = stackalloc byte[16];
            new Span<byte>(room, 16).Clear();
            var mapAt = map.Object + VarMap.MapAt;
            Assert.Equal((nint)room, VarMap.TryEmplace(mapAt, (nint)room, Map.Hash("zzz"), key, 0));
            Assert.Equal(*(nint*)(mapAt + 8), *(nint*)room);   // the game's new bucket
            Assert.Equal((byte)1, room[8]);                     // inserted
            Assert.Equal(*(nint*)(mapAt + 8) + VarMap.Value, VarMap.InsertOrGet(map.Object, key, 99));
            Assert.Null(VarMap.Temp);                          // nothing to note into

            // The thread's temporary map is this map: an insert is noted by its place, and the list ends in overflow past 64.
            VarMap.Temp = Temporary(map);
            VarMap.InsertOrGet(map.Object, key, 99);
            Assert.Equal(1, VarMap.Temp.Count);
            Assert.Equal(0u, VarMap.Temp.Slots[0]);
            Assert.False(VarMap.Temp.Overflowed);
            for (var i = 1; i < VarMap.MostTempSlots; i++) VarMap.NoteInsert(mapAt, *(nint*)(mapAt + 8) + 3 * VarMap.Bucket);
            Assert.Equal(VarMap.MostTempSlots, VarMap.Temp.Count);
            Assert.Equal(3u, VarMap.Temp.Slots[VarMap.MostTempSlots - 1]);
            Assert.False(VarMap.Temp.Overflowed);
            VarMap.NoteInsert(mapAt, *(nint*)(mapAt + 8));
            Assert.Equal(VarMap.MostTempSlots, VarMap.Temp.Count);
            Assert.True(VarMap.Temp.Overflowed);

            // Another map, or a layout that is not the one taken: nothing, or overflowed.
            var other = Temporary(map);
            other.Map += 0x30;
            VarMap.Temp = other;
            VarMap.NoteInsert(mapAt, *(nint*)(mapAt + 8));
            Assert.Equal(0, other.Count);
            Assert.False(other.Overflowed);
            VarMap.Temp = Temporary(map);
            VarMap.Temp.Mask = 3;
            VarMap.NoteInsert(mapAt, *(nint*)(mapAt + 8));
            Assert.True(VarMap.Temp.Overflowed);
            Assert.Equal(0, VarMap.Temp.Count);

            // Without the emplace's hook a miss goes to the game's InsertOrGet, and the temporary map is overflowed.
            VarMap._tryEmplace = null;
            VarMap.Temp = Temporary(map);
            Assert.Equal(0x1234, VarMap.InsertOrGet(map.Object, key, 99));
            Assert.True(VarMap.Temp.Overflowed);
            VarMap.Temp = null;
            Assert.Equal(0x1234, VarMap.InsertOrGet(map.Object, key, 99));
        }
        finally
        {
            VarMap._tryEmplace = null;
            VarMap._insertOrGet = null;
            VarMap.Temp = null;
            emplace.Disable();
            insert.Disable();
            NativeMemory.Free((void*)*(nint*)key);
            NativeMemory.Free((void*)key);
        }
    }

    // ---- the clear ----

    [UnmanagedCallersOnly] private static void CountDelete(nint block, nuint bytes) => Freed.Add((block, bytes));
    private static readonly List<(nint Block, nuint Bytes)> Freed = [];

    /// <summary>The buckets that hold a name: their probe length is neither 0 nor the end's 0xFF.</summary>
    private static nint[] Named(Map map)
    {
        var at = map.Object + VarMap.MapAt;
        var buckets = *(nint*)(at + 8);
        List<nint> named = [];
        for (var i = 0; i <= (int)*(byte*)(at + 0x18) + 1 + 7; i++)
        {
            var bucket = buckets + i * VarMap.Bucket;
            var psl = *(byte*)(bucket + 4);
            if (psl != 0 && psl != 0xFF) named.Add(bucket);
        }
        return [.. named];
    }

    /// <summary>The count is 0, no bucket holds a name, and those that did have no name, room for 15 and an empty text.</summary>
    private static void AssertEmpty(Map map, nint[] named)
    {
        var at = map.Object + VarMap.MapAt;
        Assert.Equal(0, *(int*)(at + 0x10));
        Assert.Empty(Named(map));
        foreach (var bucket in named)
        {
            Assert.Equal((0L, 15L), (*(long*)(bucket + VarMap.NameLength), *(long*)(bucket + VarMap.NameCapacity)));
            Assert.Equal((byte)0, *(byte*)(bucket + 8));
        }
    }

    [Fact]
    public void TheClearEmptiesEveryNamedBucketAndFreesTheHeapBuffersThroughTheDelete()
    {
        using var map = new Map();
        VarMap.Temp = null;
        Freed.Clear();
        var named = Named(map);
        Assert.Equal(5, named.Length);
        var longBucket = BucketOf(map, "averylongvariablename");
        var heap = *(nint*)(longBucket + 8);
        var capacity = *(ulong*)(longBucket + VarMap.NameCapacity);
        VarMap.Clear(map.Object, &CountDelete);
        Assert.Equal([(heap, (nuint)(capacity + 1))], Freed);
        AssertEmpty(map, named);
    }

    [Fact]
    public void ABigNamesBufferIsFreedFromTheBlockBeforeItWithTheHeadersBytes()
    {
        var mapObject = (nint)NativeMemory.AllocZeroed((nuint)0x30);
        var buckets = (nint)NativeMemory.AllocZeroed((nuint)(8 * VarMap.Bucket));
        var block = (nint)NativeMemory.AllocZeroed((nuint)0x2000);
        VarMap.Temp = null;
        try
        {
            var map = mapObject + VarMap.MapAt;
            *(nint*)(map + 8) = buckets;
            *(int*)(map + 0x14) = 3;
            *(byte*)(map + 0x18) = 1;
            *(int*)(map + 0x10) = 2;
            *(byte*)(buckets + 5 * VarMap.Bucket + 4) = 0xFF;
            // A short name in the first bucket, a big one (0x1100 bytes of room) in the third, its buffer 8 bytes into its block.
            *(byte*)(buckets + 4) = 1;
            *(ulong*)(buckets + VarMap.NameLength) = 3;
            *(ulong*)(buckets + VarMap.NameCapacity) = 15;
            *(byte*)(buckets + 8) = (byte)'a';
            var bucket = buckets + 2 * VarMap.Bucket;
            *(byte*)(bucket + 4) = 1;
            *(nint*)(bucket + 8) = block + 8;
            *(nint*)block = block; // the block's start, 8 bytes before the buffer, as the game's allocator lays it out
            *(ulong*)(bucket + VarMap.NameLength) = 0x1100;
            *(ulong*)(bucket + VarMap.NameCapacity) = 0x1100;

            Freed.Clear();
            VarMap.Clear(mapObject, &CountDelete);
            Assert.Equal([(block, (nuint)(0x1100 + 1 + 0x27))], Freed);
            Assert.Equal(0, *(int*)(map + 0x10));
            for (var i = 0; i < 5; i++) Assert.Equal((byte)0, *(byte*)(buckets + i * VarMap.Bucket + 4));
            Assert.Equal(0xFF, *(byte*)(buckets + 5 * VarMap.Bucket + 4));

            // An empty map: nothing freed, and a temporary map's list is still taken again.
            Freed.Clear();
            using var other = new Map();
            var temp = Temporary(other);
            temp.Map = mapObject;
            temp.Count = 3;
            temp.Overflowed = true;
            VarMap.Temp = temp;
            VarMap.Clear(mapObject, &CountDelete);
            Assert.Empty(Freed);
            Assert.Equal(0, temp.Count);
            Assert.False(temp.Overflowed);
            Assert.Equal(buckets, temp.Buckets);
            Assert.Equal(3, temp.Mask);
            Assert.Equal((byte)1, temp.MaxPsl);
        }
        finally
        {
            VarMap.Temp = null;
            NativeMemory.Free((void*)mapObject);
            NativeMemory.Free((void*)buckets);
            NativeMemory.Free((void*)block);
        }
    }

    [Fact]
    public void TheClearOfTheThreadsTemporaryMapStartsFromTheNotedPlacesAndTakesTheListAgain()
    {
        VarMap.Temp = null;
        foreach (var (noted, overflowed, sameLayout) in new[] { (1, false, true), (2, false, true), (0, false, true), (1, true, true), (1, false, false) })
        {
            using var map = new Map();
            var named = Named(map);
            var longBucket = BucketOf(map, "averylongvariablename");
            var heap = *(nint*)(longBucket + 8);
            var capacity = *(ulong*)(longBucket + VarMap.NameCapacity);
            var buckets = *(nint*)(map.Object + VarMap.MapAt + 8);
            var temp = Temporary(map);
            temp.Count = noted;
            temp.Slots[0] = (uint)((longBucket - buckets) / VarMap.Bucket);                     // the long one's place
            temp.Slots[1] = (uint)((BucketOf(map, "hello") - buckets) / VarMap.Bucket);
            temp.Overflowed = overflowed;
            if (!sameLayout) temp.Buckets += VarMap.Bucket;
            VarMap.Temp = temp;
            Freed.Clear();
            VarMap.Clear(map.Object, &CountDelete);
            Assert.Equal([(heap, (nuint)(capacity + 1))], Freed);
            AssertEmpty(map, named);
            Assert.Equal(0, temp.Count);
            Assert.False(temp.Overflowed);
            Assert.Equal((buckets, 7, (byte)*(byte*)(map.Object + VarMap.MapAt + 0x18)), (temp.Buckets, temp.Mask, temp.MaxPsl));
        }
    }
}
