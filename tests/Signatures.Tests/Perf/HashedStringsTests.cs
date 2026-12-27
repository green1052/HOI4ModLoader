using System.Runtime.InteropServices;
using System.Text;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The hashed strings' index on paper: a table's key is found through the index where there is one and by the game's
/// walk otherwise, and both agree while the table grows, changes under the index, or the game world changes.
/// </summary>
public unsafe class HashedStringsTests : IDisposable
{
    private const int Stride = HashedStrings.Stride, Hash = HashedStrings.Hash;
    private readonly nint _strings = Marshal.AllocHGlobal(1 << 16);
    private int _used;

    /// <summary>A key as the game holds it: its text in the key up to 15 characters and behind a pointer from 16, its length, its capacity and its hash.</summary>
    private void Key(byte* key, string text, uint hash)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        for (var i = 0; i < Stride; i++) key[i] = 0;
        if (bytes.Length < 16) bytes.CopyTo(new Span<byte>(key, bytes.Length));
        else
        {
            var at = (byte*)_strings + _used;
            _used += bytes.Length + 1;
            bytes.CopyTo(new Span<byte>(at, bytes.Length));
            at[bytes.Length] = 0;
            *(nint*)key = (nint)at;
        }
        *(ulong*)(key + 0x10) = (ulong)bytes.Length;
        *(ulong*)(key + 0x18) = (ulong)(bytes.Length < 16 ? 15 : bytes.Length);
        *(uint*)(key + Hash) = hash;
    }

    /// <summary>The key a lookup asks with: only its text and its hash matter. It comes from the block, so it stays.</summary>
    private byte* Asking(string text, uint hash)
    {
        var key = (byte*)_strings + _used;
        _used += Stride;
        Key(key, text, hash);
        return HashedStrings.Text(key);
    }

    private static uint HashOf(string text)
    {
        uint hash = 0x811C9DC5;
        foreach (var c in text) hash = (hash ^ c) * 0x01000193;
        return hash;
    }

    /// <summary>A table of <paramref name="count"/> keys named by their number, some in capitals.</summary>
    private byte* Table(int count, int room)
    {
        var keys = (byte*)Marshal.AllocHGlobal(Stride * room);
        for (var i = 0; i < count; i++) Key(keys + i * Stride, i % 5 == 0 ? $"NAME_{i}" : $"name_{i}", HashOf($"name_{i}"));
        return keys;
    }

    [Fact]
    public void TheWalkGivesTheFirstKeyWithTheHashAndTheTextCapitalLettersAside()
    {
        var keys = stackalloc byte[Stride * 4];
        Key(keys, "infantry", 11);
        Key(keys + Stride, "INFANTRY", 12);
        Key(keys + 2 * Stride, "artillery", 13);
        Key(keys + 3 * Stride, "infantry", 11);
        var ask = Asking("Infantry", 11);
        Assert.Equal(0, HashedStrings.Walk(keys, 4, 11, ask));
        Assert.Equal(0, new HashedStrings.Lookup().First(keys, 4, 4, 11, ask, 2)); // a small table is walked
        // The hash decides first: the same text with another hash is not the key.
        Assert.Equal(1, HashedStrings.Walk(keys, 4, 12, ask));
        Assert.Equal(-1, HashedStrings.Walk(keys, 4, 99, ask));
        Assert.Equal(-1, HashedStrings.Walk(keys, 0, 11, ask));
        // Capital letters are folded on both sides only, and only A to Z.
        var ask2 = Asking("ARTILLERY", 13);
        Assert.Equal(2, HashedStrings.Walk(keys, 4, 13, ask2));
        Assert.False(HashedStrings.Same(keys + Stride * 2, 13, Asking("artiller", 13)));
    }

    [Fact]
    public void AnIndexedTableGivesWhatTheWalkGivesWhileItGrowsAndChanges()
    {
        const int count = 40, room = 100;
        var keys = Table(count, room);
        var lookup = new HashedStrings.Lookup();
        for (var i = 0; i < count; i++) Assert.Equal(i, lookup.First(keys, count, room, HashOf($"name_{i}"), Asking(i % 5 == 0 ? $"NAME_{i}" : $"name_{i}", HashOf($"name_{i}")), 2));
        Assert.Equal(-1, lookup.First(keys, count, room, 7, Asking("nothing", 7), 2));

        // The same array grows: the new keys are found too, and the first ones still.
        for (var i = count; i < 60; i++) Key(keys + i * Stride, $"name_{i}", HashOf($"name_{i}"));
        for (var i = 0; i < 60; i++) Assert.Equal(i, lookup.First(keys, 60, room, HashOf($"name_{i}"), Asking($"name_{i}", HashOf($"name_{i}")), 2));

        // A key in the middle is replaced: the new text is found and the old one is no longer a key.
        Key(keys + 7 * Stride, "replaced", HashOf("replaced"));
        Assert.Equal(7, lookup.First(keys, 60, room, HashOf("replaced"), Asking("replaced", HashOf("replaced")), 2));
        Assert.Equal(-1, lookup.First(keys, 60, room, HashOf("name_7"), Asking("name_7", HashOf("name_7")), 2));
        for (var i = 8; i < 60; i++) Assert.Equal(i, lookup.First(keys, 60, room, HashOf($"name_{i}"), Asking($"name_{i}", HashOf($"name_{i}")), 2));
        Marshal.FreeHGlobal((nint)keys);
    }

    [Fact]
    public void AnotherGameWorldAndOtherTablesAreIndexedAnew()
    {
        const int count = 30, room = 70;
        var keys = Table(count, room);
        var lookup = new HashedStrings.Lookup();
        Assert.Equal(5, lookup.First(keys, count, room, HashOf("name_5"), Asking("name_5", HashOf("name_5")), 2));
        HashedStrings.WorldChanged();
        // The same array at another time: the index is made over, and still agrees.
        Assert.Equal(5, lookup.First(keys, count, room, HashOf("name_5"), Asking("name_5", HashOf("name_5")), 4));
        // Eight places: the ninth table puts the first out, which is then made over when asked about again.
        var others = new byte*[9];
        for (var t = 0; t < 9; t++)
        {
            others[t] = Table(count, room);
            Key(others[t], $"table_{t}", HashOf($"table_{t}"));
            Assert.Equal(0, lookup.First(others[t], count, room, HashOf($"table_{t}"), Asking($"table_{t}", HashOf($"table_{t}")), 4));
        }
        Assert.Equal(5, lookup.First(keys, count, room, HashOf("name_5"), Asking("name_5", HashOf("name_5")), 4));
        foreach (var table in others) Marshal.FreeHGlobal((nint)table);
        Marshal.FreeHGlobal((nint)keys);
    }

    [Fact]
    public void TwoKeysWithOneHashAreBothFoundAndOfTwoSameKeysTheFirstIsGiven()
    {
        var keys = stackalloc byte[Stride * 3];
        Key(keys, "one", 500);
        Key(keys + Stride, "ONE", 500);
        Key(keys + 2 * Stride, "two", 500);
        // The three of them share a place in the index: a probe goes on to the next until the text is right.
        var lookup = new HashedStrings.Lookup();
        var big = Table(16, 16);
        for (var i = 0; i < 3; i++) Buffer.MemoryCopy(keys + i * Stride, big + i * Stride, Stride, Stride);
        Assert.Equal(0, lookup.First(big, 16, 16, 500, Asking("one", 500), 2));
        Assert.Equal(2, lookup.First(big, 16, 16, 500, Asking("TWO", 500), 2));
        Assert.Equal(-1, lookup.First(big, 16, 16, 500, Asking("three", 500), 2));
        Marshal.FreeHGlobal((nint)big);
    }

    [Fact]
    public void ALongTextIsBehindTheKeysPointer()
    {
        const string text = "a_text_of_twenty_two_characters";
        var keys = stackalloc byte[Stride];
        Key(keys, text, 77);
        // From 16 characters the text is not in the key: the key holds a pointer to it.
        Assert.NotEqual((nint)keys, (nint)HashedStrings.Text(keys));
        Assert.True(HashedStrings.Same(keys, 77, Asking(text.ToUpperInvariant(), 77)));
        // Up to 15 characters the text is the key itself.
        var shortKey = stackalloc byte[Stride];
        Key(shortKey, "short", 1);
        Assert.Equal((nint)shortKey, (nint)HashedStrings.Text(shortKey));
    }

    [Fact]
    public void ThePlacesOfATableAreAPowerOfTwoFromThirtyTwoUpToTwiceItsKeys()
    {
        Assert.Equal(32, HashedStrings.PlacesFor(0));
        Assert.Equal(64, HashedStrings.PlacesFor(32));
        Assert.Equal(128, HashedStrings.PlacesFor(33));
        Assert.Equal(1 << 26, HashedStrings.PlacesFor((1 << 25) + 1));
        Assert.Equal(1 << 26, HashedStrings.PlacesFor(1 << 27));
        Assert.Equal(0u, HashedStrings.Spread(0));
        Assert.Equal(0x9E3779B1u, HashedStrings.Spread(1));
        Assert.InRange(HashedStrings.Spread(0xDEADBEEF) & 31, 0u, 31u);
    }


    public void Dispose() => Marshal.FreeHGlobal(_strings);
}
