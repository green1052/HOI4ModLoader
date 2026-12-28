using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The controller match on paper: the game's own search order, and what it says for a state's owner against sorted pairs.</summary>
public unsafe class ControllerMatchTests
{
    private const int TagToIndex = 0x340, Table = 0x348, Pairs = 0x3E0, Count = 0x3EC, Own = 0x18, Owner = 0xD8;

    /// <summary>The first pair whose key is not below the value, as a plain search would find it.</summary>
    private static int LowerBound(int[] keys, int value)
    {
        var i = 0;
        while (i < keys.Length && keys[i] < value) i++;
        return i;
    }

    /// <summary>A holder (0x400 bytes) whose pairs at +0x3E0 point to <paramref name="pairs"/> (the count at +0x3EC), with its own tag at +0x18.</summary>
    private static void Holder(byte* h, byte* pairs, int count, int own)
    {
        *(nint*)(h + Pairs) = (nint)pairs;
        *(int*)(h + Count) = count;
        *(int*)(h + Own) = own;
    }

    private static void State(byte* s, int owner) => *(int*)(s + Owner) = owner;

    /// <summary>A game state with a tag table at +0x348: the raw tags 1 and 5 are one country, 2 and 3 another, 4 its own.</summary>
    private static byte[] Game()
    {
        var game = new byte[0x400];
        fixed (byte* g = game)
        {
            *(nint*)(g + TagToIndex) = (nint)(g + Table);
            *(int*)(g + Table + 4) = 0;
            *(int*)(g + Table + 8) = 1;
            *(int*)(g + Table + 12) = 1;
            *(int*)(g + Table + 16) = 2;
            *(int*)(g + Table + 20) = 0;
        }
        return game;
    }

    [Fact]
    public void TheCandidateIsTheFirstPairNotBelowTheOwnerAndTheOwnTagWhenThereIsNone()
    {
        var random = new Random(20261228);
        var game = Game();
        var holder = new byte[0x400];
        var state = new byte[0x100];
        var pairs = new byte[8 * 40];
        fixed (byte* g = game, s = state, h = holder, p = pairs)
        {
            var table = (uint*)(g + Table);
            for (var round = 0; round < 2000; round++)
            {
                var n = random.Next(0, 40);
                var keys = new int[n];
                for (var i = 0; i < n; i++) keys[i] = random.Next(-50, 50);
                Array.Sort(keys);
                for (var i = 0; i < n; i++)
                {
                    *(int*)(p + 8 * i) = keys[i];
                    *(int*)(p + 8 * i + 4) = random.Next(1, 6);
                }
                var own = random.Next(1, 6);
                var owner = random.Next(-60, 60);
                Holder(h, p, n, own);
                State(s, owner);
                // The search finds the first key not below the owner's tag; it names a controller only when that key is the owner's tag itself.
                var at = LowerBound(keys, owner);
                var candidate = at < n && keys[at] == owner ? *(int*)(p + 8 * at + 4) : own;
                var expected = candidate == own || (candidate != 0 && own != 0 && table[candidate] == table[own]) ? (byte)1 : (byte)0;
                Assert.Equal(expected, ControllerMatch.Matches((nint)h, (nint)s, (nint)g, TagToIndex));
            }
        }
    }

    [Fact]
    public void NoPairsOrNoHolderOrNoStateSayNoAndTheSamenessNeedsAGameState()
    {
        var game = Game();
        var holder = new byte[0x400];
        var state = new byte[0x100];
        var pairs = new byte[8 * 2];
        fixed (byte* g = game, s = state, h = holder, p = pairs)
        {
            State(s, 7);
            Holder(h, p, 0, 3);
            Assert.Equal((byte)1, ControllerMatch.Matches((nint)h, (nint)s, (nint)g, TagToIndex)); // the own tag alone
            *(int*)(h + Own) = 0;
            Assert.Equal((byte)1, ControllerMatch.Matches((nint)h, (nint)s, (nint)g, TagToIndex)); // nothing against nothing

            *(int*)p = 10; *(int*)(p + 4) = 2; *(int*)(p + 8) = 20; *(int*)(p + 12) = 3;
            Holder(h, p, 2, 5);
            State(s, 15);
            Assert.Equal((byte)1, ControllerMatch.Matches((nint)h, (nint)s, (nint)g, TagToIndex)); // no pair has the key 15: the own tag
            State(s, 20);
            Assert.Equal((byte)0, ControllerMatch.Matches((nint)h, (nint)s, (nint)g, TagToIndex)); // the pair with the key 20: 3 against 5
            State(s, 10);
            Assert.Equal((byte)0, ControllerMatch.Matches((nint)h, (nint)s, (nint)g, TagToIndex)); // the pair with the key 10: 2 against 5
            State(s, 21);
            Assert.Equal((byte)1, ControllerMatch.Matches((nint)h, (nint)s, (nint)g, TagToIndex)); // above both keys: the own tag
            State(s, 20);
            *(int*)(h + Own) = 2;
            Assert.Equal((byte)1, ControllerMatch.Matches((nint)h, (nint)s, (nint)g, TagToIndex)); // 3 and 2 are one country
            Assert.Equal((byte)0, ControllerMatch.Matches((nint)h, (nint)s, 0, TagToIndex));        // no game state: never the same
            Assert.Equal((byte)0, ControllerMatch.Matches(0, (nint)s, (nint)g, TagToIndex));
            Assert.Equal((byte)0, ControllerMatch.Matches((nint)h, 0, (nint)g, TagToIndex));
            *(nint*)(h + Pairs) = 0;                                                               // a count without pairs: as none, so the own tag
            Assert.Equal((byte)1, ControllerMatch.Matches((nint)h, (nint)s, (nint)g, TagToIndex));

            Assert.Equal((byte)1, ControllerMatch.Same((nint)g, TagToIndex, 1, 5));
            Assert.Equal((byte)0, ControllerMatch.Same((nint)g, TagToIndex, 1, 4));
            Assert.Equal((byte)0, ControllerMatch.Same(0, TagToIndex, 1, 1));
        }
    }
}
