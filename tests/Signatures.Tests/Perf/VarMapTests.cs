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
}
