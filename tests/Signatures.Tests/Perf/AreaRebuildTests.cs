using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The areas' pieces on paper: the pair index finds what one by one finds and keeps the first of a pair met twice; two
/// lists of pairs share one as every-against-every says; a province is in an area's list as one by one says.
/// </summary>
public unsafe class AreaRebuildTests
{
    private static bool OneByOne(byte* first, int a, byte* second, int b)
    {
        for (var i = 0; i < a; i++)
            for (var j = 0; j < b; j++)
                if (new ReadOnlySpan<byte>(first + 16L * i, 16).SequenceEqual(new ReadOnlySpan<byte>(second + 16L * j, 16))) return true;
        return false;
    }

    [Fact]
    public void TwoListsOfPairsShareOneAsEveryAgainstEverySays()
    {
        var random = new Random(11);
        var first = (byte*)Marshal.AllocHGlobal(700 * 16);
        var second = (byte*)Marshal.AllocHGlobal(700 * 16);
        int[] counts = [0, 1, 2, 15, 16, 17, 63, 64, 65, 100, 255, 256, 257, 600];
        for (var a = 0; a < counts.Length; a++)
            for (var b = 0; b < counts.Length; b++)
                for (var round = 0; round < 4; round++)
                {
                    random.NextBytes(new Span<byte>(first, counts[a] * 16));
                    random.NextBytes(new Span<byte>(second, counts[b] * 16));
                    if (round % 2 == 0 && counts[a] > 3 && counts[b] > 3)
                    {
                        // A shared pair, in the first list twice (the index keeps the first) and in the second once.
                        Buffer.MemoryCopy(second + 16L * (counts[b] / 2), first + 16L * 1, 16, 16);
                        if (counts[a] > 9) Buffer.MemoryCopy(second + 16L * (counts[b] / 2), first + 16L * 7, 16, 16);
                    }
                    if (round == 3 && counts[a] > 3 && counts[b] > 3)
                        Buffer.MemoryCopy(second + 16L * (counts[b] / 2), first + 16L * (counts[a] - 1), 16, 16); // the very last one
                    Assert.Equal(OneByOne(first, counts[a], second, counts[b]), AreaRebuild.CommonPair(first, counts[a], second, counts[b]));
                    Assert.Equal(OneByOne(first, counts[a], second, counts[b]), AreaRebuild.CommonPair(second, counts[b], first, counts[a]));
                }
        Marshal.FreeHGlobal((nint)first);
        Marshal.FreeHGlobal((nint)second);
    }

    [Fact]
    public void TwoListsShareNothingAndNothingSharesAnything()
    {
        var pairs = stackalloc byte[16 * 20];
        var others = stackalloc byte[16 * 20];
        for (var i = 0; i < 20 * 16; i++) { pairs[i] = (byte)i; others[i] = (byte)(i * 7 + 1); }
        Assert.False(AreaRebuild.CommonPair(pairs, 20, others, 20));
        Assert.True(AreaRebuild.CommonPair(pairs, 20, pairs + 16 * 3, 16)); // the same list, moved by three
        Assert.False(AreaRebuild.CommonPair(null, 20, pairs, 20));
        Assert.False(AreaRebuild.CommonPair(pairs, 0, pairs, 20));
        Assert.False(AreaRebuild.CommonPair(pairs, 20, pairs, -1));
    }

    [Fact]
    public void TheIndexKeepsTheFirstOfAPairMetTwiceAndStartsOverEmpty()
    {
        var index = new AreaRebuild.PairIndex();
        Assert.True(index.Reset(20));
        Assert.True(index.InsertFirst(5, 6, 1));
        Assert.True(index.InsertFirst(5, 6, 2));
        Assert.Equal(1, index.Find(5, 6));
        Assert.Equal(-1, index.Find(5, 7));
        Assert.Equal(-1, index.Find(0, 0));
        Assert.True(index.Reset(1000));
        for (var i = 0; i < 1000; i++) Assert.True(index.InsertFirst((ulong)i, 7, i));
        Assert.Equal(999, index.Find(999, 7));
        Assert.True(index.InsertFirst(5000, 8, 1)); // a thousand in: still room
        Assert.Equal(1, index.Find(5000, 8));
        Assert.True(index.Reset(1000)); // kept, with a new generation
        Assert.Equal(-1, index.Find(999, 7));
        Assert.Equal(-1, index.Find(5, 6));
        Assert.False(index.Reset(70000)); // more than twice its largest size
        Assert.True(index.Reset(70000 / 3));
    }

    [Fact]
    public void AProvinceIsInAnAreasListAsOneByOneSays()
    {
        var provinces = stackalloc nint[70];
        for (var i = 0; i < 70; i++) provinces[i] = 100 + i * 3;
        for (var count = 0; count <= 69; count++)
        {
            nint expected = 0;
            for (var i = 0; i < count; i++) if (provinces[i] == 100 + 36 * 3) expected = provinces[i];
            Assert.Equal(expected != 0, AreaRebuild.Holds(provinces, count, 100 + 36 * 3));
            Assert.False(AreaRebuild.Holds(provinces, count, 101));
        }
        Assert.False(AreaRebuild.Holds(null, 5, 1));
    }

    private static readonly List<nint> Destroyed = [];
    private static nint _vtable;

    [UnmanagedCallersOnly] private static void Destroy(nint dead, int flag) { if (flag == 1) Destroyed.Add(dead); }
    [UnmanagedCallersOnly] private static nint Other(nint key, nint manager) => (ulong)key >> 12 == 1 ? (nint)(0x5000UL + ((ulong)key & 0xFFF)) : 0;

    /// <summary>
    /// The matching on paper: twenty entries of 0xC0 bytes (the key in the first 16, the area's place at 0x10), the
    /// first fifteen keyed (100 + j, 0), the last five (0, 0x5000 + j); and the areas' list with a vtable whose first
    /// slot notes what is destroyed.
    /// </summary>
    private sealed class Conference : IDisposable
    {
        private readonly byte* _block = (byte*)NativeMemory.AllocZeroed(0x4000);
        internal readonly nint Entries, Existing;
        private readonly nint* _areas;
        private readonly nint* _table;

        internal Conference()
        {
            var data = _block + 0x100;                        // the entries
            var areaObjects = _block + 0x2000;               // twenty areas of 0x80 bytes
            _areas = (nint*)(_block + 0x1000);               // the areas' list
            Entries = (nint)_block;
            *(byte**)Entries = data;
            *(int*)(Entries + 0x0C) = 20;
            for (var j = 0; j < 20; j++)
            {
                var entry = data + j * 0xC0L;
                if (j < 15) *(ulong*)entry = (ulong)(100 + j);
                else *(ulong*)(entry + 8) = 0x5000UL + (ulong)j;
            }
            _table = (nint*)NativeMemory.AllocZeroed(8 * 4);
            _table[0] = (nint)(delegate* unmanaged<nint, int, void>)&Destroy;
            _vtable = (nint)_table;
            for (var i = 0; i < 20; i++)
            {
                var area = areaObjects + i * 0x80L;
                *(nint*)area = _vtable;
                _areas[i] = (nint)area;
            }
            Existing = (nint)(_block + 0x10);
            *(nint*)Existing = (nint)_areas;
        }

        /// <summary>Puts the areas' keys and count.</summary>
        internal void Keys(params ulong[] keys)
        {
            for (var i = 0; i < keys.Length; i++) *(ulong*)(_areas[i] + 0x70) = keys[i];
            *(int*)(Existing + 0x0C) = keys.Length;
        }

        internal nint Area(int index) => _areas[index];
        internal int Count => *(int*)(Existing + 0x0C);
        internal nint Taken(int entry) => *(nint*)(*(nint*)Entries + entry * 0xC0L + 0x10);

        public void Dispose()
        {
            NativeMemory.Free(_block);
            NativeMemory.Free(_table);
        }
    }

    [Fact]
    public void TheEntriesTakeTheirAreasAndTheDuplicatesGoLastFirst()
    {
        using var conference = new Conference();
        var c = conference;
        Span<ulong> keys = stackalloc ulong[17];
        for (var i = 0; i <= 13; i++) keys[i] = i == 12 ? 0x1010UL : i == 13 ? 999UL : (ulong)(100 + i); // 12 resolves to entry 16, 13 matches nothing
        keys[14] = 103;                                           // a duplicate of entry 3
        keys[15] = 0x1011;                                        // resolves to entry 17
        keys[16] = 104;                                           // a duplicate of entry 4
        conference.Keys(keys.ToArray());
        // What the list held, noted before anything moves.
        var before = Enumerable.Range(0, 17).Select(conference.Area).ToArray();
        Destroyed.Clear();
        Assert.True(AreaRebuild.MatchEntries(conference.Existing, 0, conference.Entries, &Other));
        Assert.Equal(15, conference.Count);
        for (var i = 0; i < 12; i++) Assert.Equal(before[i], conference.Taken(i)); // the first twelve entries, their own areas
        Assert.Equal(before[12], conference.Taken(16));
        Assert.Equal(before[15], conference.Taken(17));
        foreach (var entry in new[] { 12, 13, 14, 15, 18, 19 }) Assert.Equal(0, conference.Taken(entry)); // entries nobody took
        // The list after the two went: 0 to 13, then 15 (which took 16's place, then 14's).
        var list = *(nint**)conference.Existing;
        for (var i = 0; i <= 13; i++) Assert.Equal(before[i], list[i]);
        Assert.Equal(before[15], list[14]);
        Assert.Equal(new[] { before[16], before[14] }, Destroyed); // the last first
    }

    [Fact]
    public void FewEntriesAreLeftToTheGameAndNoAreasIsDone()
    {
        using var conference = new Conference();
        Assert.True(AreaRebuild.MatchEntries(conference.Existing, 0, conference.Entries, &Other)); // no areas: nothing to do
        Assert.False(AreaRebuild.MatchEntries(0, 0, conference.Entries, &Other));
        Assert.False(AreaRebuild.MatchEntries(conference.Existing, 0, 0, &Other));
        conference.Keys(100, 101, 102);
        *(int*)(conference.Entries + 0x0C) = 15;
        Assert.False(AreaRebuild.MatchEntries(conference.Existing, 0, conference.Entries, &Other)); // few entries: the game's own matching
        Assert.Equal(0, conference.Taken(0));
    }

    [Fact]
    public void TheAreasCalleesAndFlagsAreCodeAndDataOfTheInstalledGame()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var add = image.FindAll(Performance.Signatures.AreaAddProvince)[0];
        var (register, push, guard, flag) = AreaRebuild.ReadProvince(add);
        Assert.True(image.InCode(register, 1));
        Assert.True(image.InCode(push, 1));
        Assert.True(image.InData(guard, 1));
        Assert.True(image.InData(flag, 1));
        Assert.Equal(guard + 1, flag); // the two flags are next to each other
        var match = image.FindAll(Performance.Signatures.AreaMatchEntries)[0];
        Assert.True(image.InCode(AreaRebuild.ReadAlternative(match), 1));
        Assert.True(image.InCode(image.FindAll(Performance.Signatures.AreaCommonPairs)[0], 1));
    }
}
