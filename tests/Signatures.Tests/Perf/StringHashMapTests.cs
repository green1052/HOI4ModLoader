using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The string hash map's find on made-up data: an entry is found by its key's remembered hash and its bytes, with
/// the hash as the game's; and the game's function as the installed game has it.
/// </summary>
public unsafe class StringHashMapTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    /// <summary>A hash map of 8 buckets with its entries, each a string at its +0x10, chained by the game's hash.</summary>
    private sealed class Map : IDisposable
    {
        private readonly nint _m = (nint)NativeMemory.AllocZeroed((nuint)0x2000);
        private readonly List<nint> _heap = [];
        internal readonly nint At, Buckets;
        private uint _used;

        internal Map(params string[] keys)
        {
            At = _m + 0x100;
            Buckets = _m + 0x200;
            *(uint*)(At + 4) = 8;
            *(nint*)(At + 8) = Buckets;
            foreach (var key in keys) Add(key);
        }

        /// <summary>An entry whose string at +0x10 is the key, in the bucket of the game's hash; its node chained after the ones there.</summary>
        private void Add(string key)
        {
            var node = _m + 0x800 + (nint)((long)_used++ * 0x100);
            var entry = node + 0x40;
            var bytes = new byte[Encoding.ASCII.GetByteCount(key) + 1];          // a zero at its end, as the game's hash reads it
            Encoding.ASCII.GetBytes(key).CopyTo(bytes, 0);
            fixed (byte* k = bytes)
            {
                uint hash = 0;
                for (var p = k; *p != 0; p++) hash = unchecked((hash + (uint)*(sbyte*)p) * 0x3D);
                var bucket = Buckets + (nint)(hash % 8) * 8;
                var last = *(nint*)bucket;
                if (last == 0) *(nint*)bucket = node;
                else { while (*(nint*)(last + 8) != 0) last = *(nint*)(last + 8); *(nint*)(last + 8) = node; }
                *(nint*)node = entry;
                if (bytes.Length - 1 <= 15) bytes.AsSpan(0, bytes.Length - 1).CopyTo(new Span<byte>((void*)(entry + 0x10), bytes.Length - 1));
                else
                {
                    var block = (nint)NativeMemory.AllocZeroed((nuint)bytes.Length);
                    _heap.Add(block);
                    bytes.AsSpan(0, bytes.Length - 1).CopyTo(new Span<byte>((void*)block, bytes.Length - 1));
                    *(nint*)(entry + 0x10) = block;
                }
                *(long*)(entry + 0x10 + 0x10) = bytes.Length - 1;
                *(long*)(entry + 0x10 + 0x18) = bytes.Length - 1 <= 15 ? 15 : (long)(bytes.Length - 1);
            }
        }

        /// <summary>A key as the game passes it: the MSVC string.</summary>
        internal nint Key(string key)
        {
            var at = _m + 0x1800;
            new Span<byte>((void*)at, 0x20).Clear();                                             // a zero after every key
            var bytes = Encoding.ASCII.GetBytes(key);
            if (bytes.Length <= 15) bytes.CopyTo(new Span<byte>((void*)at, bytes.Length));
            else
            {
                var block = (nint)NativeMemory.AllocZeroed((nuint)bytes.Length + 1);               // a zero at its end
                _heap.Add(block);
                bytes.CopyTo(new Span<byte>((void*)block, bytes.Length));
                *(nint*)at = block;
            }
            *(long*)(at + 0x10) = bytes.Length;
            *(long*)(at + 0x18) = bytes.Length <= 15 ? 15 : (long)bytes.Length;
            return at;
        }

        internal nint Find(string key, out bool fast)
        {
            var ok = StringHashMap.TryFind(At, Key(key), new StringHashMap.Place[64], out var found);
            fast = ok;
            return found;
        }

        public void Dispose()
        {
            NativeMemory.Free((void*)_m);
            foreach (var block in _heap) NativeMemory.Free((void*)block);
        }
    }

    [Fact]
    public void AnEntryIsFoundByItsKeysHashAndBytes()
    {
        using var map = new Map("germany", "soviet", "abc", "abd", new string('x', 60), "");
        Assert.Equal(map.Find("germany", out var fast), map.Find("germany", out _));
        Assert.True(fast);
        Assert.NotEqual(0, map.Find("soviet", out fast));
        Assert.NotEqual(0, map.Find("abc", out _));
        Assert.NotEqual(map.Find("abc", out _), map.Find("abd", out _));                 // the same first and last bytes, the middle differs
        Assert.NotEqual(0, map.Find(new string('x', 60), out _));                        // longer than the remembered room
        Assert.NotEqual(0, map.Find("", out _));                                         // the empty key
        Assert.Equal((0, true), (map.Find("nothing", out fast), fast));                   // not there: 0, without the game
        Assert.Equal((0, true), (map.Find("germanyx", out fast), fast));                  // another length
    }

    [Fact]
    public void TheHashIsTheGamesAndAnEmptyMapIsTheGames()
    {
        var places = new StringHashMap.Place[64];
        byte* a = stackalloc byte[8], b = stackalloc byte[3];
        "GER_123"u8.CopyTo(new Span<byte>(a, 7));                                    // a zero at its end
        b[0] = 0xFF;
        b[1] = (byte)'z';
        {
            // The same key twice: remembered the second time, the same hash.
            var first = StringHashMap.Hash(a, 7, places);
            Assert.Equal(first, StringHashMap.Hash(a, 7, places));
            Assert.Equal(Hash61("GER_123"u8), first);
            Assert.Equal(Hash61(new byte[] { 0xFF, (byte)'z' }), StringHashMap.Hash(b, 2, places));   // a byte above 127 counts as signed
        }
        using var empty = new Map();
        *(uint*)(empty.At + 4) = 0;                                                           // no capacity
        Assert.False(StringHashMap.TryFind(empty.At, empty.Key("a"), places, out _));
        Assert.False(StringHashMap.TryFind(empty.At, 0, places, out _));
        var map = (nint)NativeMemory.AllocZeroed((nuint)0x40);
        try { *(uint*)(map + 4) = 8; Assert.False(StringHashMap.TryFind(map, empty.Key("a"), places, out _)); } // no buckets
        finally { NativeMemory.Free((void*)map); }

        static uint Hash61(ReadOnlySpan<byte> bytes)
        {
            uint hash = 0;
            foreach (var c in bytes) hash = unchecked((hash + (uint)(sbyte)c) * 0x3D);
            return hash;
        }
    }

    [Fact]
    public void TheFunctionIsWhereItsPatternSaysAndShapedAsTheGameHasIt()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.StringHashMapFind)[0];
        Assert.Equal(0xA8BFD0, at - image.Base);
        // The hash is the game's Hash61; the entry's string at +0x10 (its clones': +0x28).
        Assert.Equal(image.Base + 0x2559100, at + 0x23 + 5 + *(int*)(at + 0x24));
        Assert.Equal((0x48, 0x8D, 0x4E, 0x10), (*(byte*)(at + 0x56), *(byte*)(at + 0x57), *(byte*)(at + 0x58), *(byte*)(at + 0x59)));
        Assert.Equal(image.Base + 0x2559100, image.Base + 0x5A36C0 + 0x23 + 5 + *(int*)(image.Base + 0x5A36C0 + 0x24));
    }
}
