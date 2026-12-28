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
}
