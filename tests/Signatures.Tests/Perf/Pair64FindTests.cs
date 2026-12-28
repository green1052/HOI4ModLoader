using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The pair-keyed Robin-Hood find on paper: the bucket's value by the pair's hash, along the probe lengths, and nothing beyond them.</summary>
public class Pair64FindTests
{
    private const int Stride = 0x18;

    // The game's hash of the pair: the first word above the second, times 0x49631A45, the halves as signed words xored, masked.
    private static int Place(uint first, uint second, int mask)
    {
        var product = unchecked((((ulong)first << 32) | second) * 0x49631A45UL);
        return (int)((((long)(int)(uint)(product >> 32)) ^ ((long)(int)(uint)product)) & mask);
    }

    [Fact]
    public unsafe void TheValueOfThePairsBucketAlongTheProbeLengths()
    {
        fixed (byte* memory = new byte[0x20 + 8 * Stride])
        {
            var map = memory;
            var buckets = memory + 0x20;
            *(nint*)(map + 0x08) = (nint)buckets;
            *(int*)(map + 0x14) = 7;
            uint a = 0x12345678, b = 0x9ABCDEF0, c = 7, d = 1;
            var place = Place(a, b, 7);
            Assert.Equal(place, Pair64Find.Place(a, b, 7));
            while (Place(c, d, 7) != place) d++; // a second pair with the same home: it sits one place further, with probe length 2
            // A chain of two at the hash's place: the pair (a, b) with probe length 1 and (c, d) with 2.
            var first = buckets + place * Stride;
            var second = first + Stride;
            first[4] = 1;
            *(uint*)(first + 8) = a;
            *(uint*)(first + 12) = b;
            *(ulong*)(first + 0x10) = 0x1111;
            second[4] = 2;
            *(uint*)(second + 8) = c;
            *(uint*)(second + 12) = d;
            *(ulong*)(second + 0x10) = 0x2222;

            Assert.Equal((nint)(first + 0x10), (nint)Pair64Find.Probe(map, a, b));
            Assert.Equal((nint)(second + 0x10), (nint)Pair64Find.Probe(map, c, d));
            // The words swapped are another key, and so is a key with the same second word only.
            Assert.True(Pair64Find.Probe(map, b, a) == null);
            Assert.True(Pair64Find.Probe(map, a, d) == null);
            // A key landing on an empty place (not the chain's two places) is not found: the chain is walked only as far as its probe lengths.
            uint empty = 0;
            while (Place(1, empty, 7) == place || Place(1, empty, 7) == ((place + 1) & 7)) empty++;
            Assert.True(Pair64Find.Probe(map, 1, empty) == null);

            *(int*)(map + 0x14) = -1;
            Assert.True(Pair64Find.Probe(map, a, b) == null);
            *(int*)(map + 0x14) = 7;
            *(nint*)(map + 0x08) = 0;
            Assert.True(Pair64Find.Probe(map, a, b) == null);
            Assert.True(Pair64Find.Probe(null, a, b) == null);
        }
    }

    [Fact]
    public unsafe void EachPairIsFoundAtThePlaceItsHashPutsIt()
    {
        // Sixteen pairs (i, 0x55) in a map of 32 places, each at the place its hash gives (a pair whose place is taken is left out).
        fixed (byte* memory = new byte[0x20 + 32 * Stride])
        {
            var map = memory;
            var buckets = memory + 0x20;
            *(nint*)(map + 0x08) = (nint)buckets;
            *(int*)(map + 0x14) = 31;
            var placed = 0;
            for (uint i = 0; i < 16; i++)
            {
                var home = Place(i, 0x55, 31);
                var b = buckets + home * Stride;
                if (b[4] != 0) continue;
                b[4] = 1;
                *(uint*)(b + 8) = i;
                *(uint*)(b + 12) = 0x55;
                *(ulong*)(b + 0x10) = 0x1000UL + i;
                placed++;
            }
            Assert.True(placed >= 8);
            for (uint i = 0; i < 16; i++)
            {
                var home = Place(i, 0x55, 31);
                var found = Pair64Find.Probe(map, i, 0x55);
                if (*(uint*)(buckets + home * Stride + 8) == i && buckets[home * Stride + 4] != 0)
                {
                    Assert.Equal((nint)(buckets + home * Stride + 0x10), (nint)found);
                    Assert.Equal(0x1000UL + i, *(ulong*)found);
                }
                else Assert.True(found == null); // its place is another pair's, and the next place is empty
            }
            Assert.True(Pair64Find.Probe(map, 3, 0x56) == null);
        }
    }
}
