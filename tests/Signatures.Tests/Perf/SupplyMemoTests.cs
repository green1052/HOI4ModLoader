using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The supply memo on paper: the least distance over a province's nodes is what the game's walk works out, the map's
/// probe walks the buckets as the game's map does, and a thread's memo binds to one empty map for one scope.
/// </summary>
public unsafe class SupplyMemoTests
{
    [UnmanagedCallersOnly] private static byte* ProvinceOf(byte* self, int province) => (byte*)(province + 1);
    [UnmanagedCallersOnly] private static long* Distance(byte* province, long* to, int other) { *to = other * 1000L; return to; }

    /// <summary>A supply system with three provinces' records over four nodes, a game state whose provinces are numbered, and the multiplier 50000.</summary>
    private static void World(out byte* system, out byte** state, out long* multiplier)
    {
        var lut = (int*)NativeMemory.AllocZeroed(8 * 4);
        var records = (byte*)NativeMemory.AllocZeroed(2 * 0xD8);
        var nodes = (byte*)NativeMemory.AllocZeroed(4 * 0xE8);
        system = (byte*)NativeMemory.AllocZeroed(0x100);
        *(nint*)(system + 0x40) = (nint)lut;
        *(nint*)(system + 0x58) = (nint)records;
        *(nint*)(system + 0xB8) = (nint)nodes;
        lut[5] = 1;
        lut[6] = 0;
        lut[7] = -1;
        var pairs = (byte*)NativeMemory.AllocZeroed(4 * 0x10);
        ushort[] nodeOf = [0, 1, 2, 3], countryOf = [2, 3, 2, 2];
        for (var i = 0; i < 4; i++)
        {
            *(ushort*)(pairs + 0x10 * i) = nodeOf[i];
            *(ushort*)(pairs + 0x10 * i + 2) = countryOf[i];
        }
        var record = records + 0xD8;
        *(nint*)(record + 0x30) = (nint)pairs;
        *(int*)(record + 0x3C) = 4;
        int[] other = [7, 1, 1, 9];
        long[] own = [100, 10, SupplyMemo.Sentinel, -5000];
        for (var i = 0; i < 4; i++)
        {
            *(int*)(nodes + 0xE8 * i + 4) = other[i];
            *(long*)(nodes + 0xE8 * i + 0x98) = own[i];
        }
        // The game state's object at +8 (its table pointer is the game state's +8): the first call gives the province.
        var table = (nint*)NativeMemory.Alloc(8);
        // 0x48, not the game state's 0x10: the test writes the tag table's pointer at +0x40, which has to be inside the block.
        var game = (byte*)NativeMemory.AllocZeroed(0x48);
        table[0] = (nint)(delegate* unmanaged<byte*, int, byte*>)&ProvinceOf;
        *(nint*)(game + 8) = (nint)table;
        state = (byte**)NativeMemory.AllocZeroed(8);
        *state = game;
        multiplier = (long*)NativeMemory.AllocZeroed(8);
        *multiplier = 50000;
    }

    [Fact]
    public unsafe void TheLeastDistanceIsOverTheCountrysNodesThatAreNotAtTheSentinel()
    {
        World(out var system, out var state, out var multiplier);
        long Least(int province, uint country) => SupplyMemo.Least(system, province, country, state, multiplier, &Distance);
        // Node 3: its own -5000 plus 4500 of the province's 9000 over two; node 0: 100 plus 3500.
        Assert.Equal(-500, Least(5, 2));
        Assert.Equal(510, Least(5, 3));
        Assert.Equal(SupplyMemo.Most, Least(5, 4));
        Assert.Equal(SupplyMemo.Most, Least(6, 2)); // a record without pairs
        Assert.Equal(SupplyMemo.Most, Least(7, 2)); // no record
        // A tag names its country through the tag table: tag 1 is index 1, tag 2 index 3; the tag 0 is 0.
        var table = (uint*)NativeMemory.AllocZeroed(8 * 4);
        table[1] = 1;
        table[2] = 3;
        table[3] = 3;
        *(nint*)(*state + 0x40) = (nint)table;
        var tag = stackalloc uint[1];
        tag[0] = 2;
        Assert.Equal(3u, SupplyMemo.Country(tag, state, 0x40));
        tag[0] = 0;
        Assert.Equal(0u, SupplyMemo.Country(tag, state, 0x40));
        tag[0] = 3;
        Assert.Equal(510, Least(5, SupplyMemo.Country(tag, state, 0x40)));
        *state = null;
        tag[0] = 3;
        Assert.Equal(3u, SupplyMemo.Country(tag, state, 0x40)); // without a game state the tag is the country
    }

    [Fact]
    public unsafe void TheProbeWalksTheBucketsWhileTheirLengthLetsTheKeyBeFurtherOn()
    {
        var map = (byte*)NativeMemory.AllocZeroed(0x20);
        var buckets = (byte*)NativeMemory.AllocZeroed(8 * 0x18);
        *(nint*)(map + 8) = (nint)buckets;
        *(int*)(map + 0x14) = 7;
        void Put(int index, int probe, int key) { buckets[0x18 * index + 4] = (byte)probe; *(int*)(buckets + 0x18 * index + 8) = key; }
        Put(1, 1, 5);
        Put(2, 2, 42);
        Put(3, 1, 7);
        Put(4, 0xFF, 9);
        nint Found(uint hash, int key) => (nint)SupplyMemo.Probe(map, hash, key);
        Assert.Equal((nint)(buckets + 0x30), Found(1, 42));  // the second of the place's run
        Assert.Equal((nint)(buckets + 0x18), Found(1, 5));
        Assert.Equal((nint)(buckets + 0x48), Found(3, 7));
        Assert.Equal(0, Found(2, 7));                       // a shorter entry ends the look before it
        Assert.Equal(0, Found(1, 6));                       // the run ends, and the next entry is shorter
        Assert.Equal((nint)(buckets + 0x60), Found(4, 9));  // a deleted bucket is compared as the game does
        Assert.Equal(0, Found(3, 42));                      // another place of the table
        Assert.Equal(0, Found(0, 42));                      // an empty bucket ends the look at once
        *(int*)(map + 0x14) = -1;
        Assert.Equal(0, Found(1, 5));
        Assert.Equal(0, (nint)SupplyMemo.Probe(null, 1, 5));
    }

    [Fact]
    public unsafe void AThreadsMemoBindsToOneEmptyMapForOneScope()
    {
        var empty = (byte*)NativeMemory.AllocZeroed(0x20);
        var full = (byte*)NativeMemory.AllocZeroed(0x20);
        *(int*)(full + 0x14) = 7;
        var memo = new SupplyMemo.Memo();
        Assert.False(memo.TryLookup(empty, 5, out _)); // no scope

        Assert.True(memo.Enter(100));                   // 32768 places at least
        Assert.False(memo.TryProbe(empty, 5, out _));
        Assert.True(memo.TryLookup(empty, 5, out var place));
        Assert.Equal(5, place);
        memo.Value(place) = 77;
        Assert.True(memo.TryLookup(empty, 5, out place));
        Assert.Equal(77, memo.Value(place));
        Assert.True(memo.TryProbe(empty, 5, out var value));
        Assert.Equal(77, value);
        Assert.False(memo.TryLookup(full, 6, out _));  // bound to the first map
        Assert.True(memo.Enter(1));                     // a scope in the scope does not touch the memo
        Assert.False(memo.TryLookup(empty, 5, out _));
        memo.Leave();
        Assert.True(memo.TryLookup(empty, 5, out _));
        Assert.False(memo.TryLookup(empty, 70000, out _)); // beyond the room: off for the rest of the scope
        Assert.False(memo.TryLookup(empty, 5, out _));
        memo.Leave();
        Assert.False(memo.TryLookup(empty, 5, out _));

        Assert.True(memo.Enter(100));                   // a new scope: a new generation, the same map again
        Assert.True(memo.TryLookup(empty, 5, out place));
        Assert.Equal(SupplyMemo.Sentinel, memo.Value(place));
        memo.Value(place) = 1;
        memo.Leave();
        Assert.True(memo.Enter(100));
        Assert.False(memo.TryLookup(full, 5, out _));    // a map that is not empty turns the memo off
        Assert.False(memo.TryLookup(empty, 5, out _));
        memo.Leave();
        Assert.True(memo.Enter(70000));                 // 65536 places at most
        Assert.True(memo.TryLookup(empty, 65535, out _));
        memo.Leave();
    }
}
