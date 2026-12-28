using System.Text;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The case-insensitive find on paper: the lowercased hash, strnicmp's equality, the walk along the probe lengths and its text behind a pointer or inside the bucket.</summary>
public class CiRobinHoodTests
{
    private static unsafe byte* Text(byte* memory, int at, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        fixed (byte* source = bytes) Buffer.MemoryCopy(source, memory + at, (nuint)bytes.Length, (nuint)bytes.Length);
        return memory + at;
    }

    [Fact]
    public unsafe void TheHashIsFnv1aOverTheLowercasedBytes()
    {
        fixed (byte* memory = new byte[64])
        {
            Assert.Equal(0x811C9DC5u, CiRobinHood.Hash(memory, 0));
            var text = Text(memory, 0, "aBc");
            Assert.Equal(CiRobinHood.Hash(Text(memory, 32, "abc"), 3), CiRobinHood.Hash(text, 3));
            uint h = 0x811C9DC5u;
            foreach (var c in "abc") h = (h ^ c) * 0x01000193u;
            Assert.Equal(h, CiRobinHood.Hash(text, 3));
            // Digits and the bytes above the letters are not letters: 0x41 and 0x5A are lowered, 0x40 and 0x5B are not, and so is nothing above 0x7F.
            Assert.Equal(CiRobinHood.Hash(Text(memory, 32, "@a[z{"), 5), CiRobinHood.Hash(Text(memory, 8, "@A[Z{"), 5));
            memory[32] = 0xE9; memory[8] = 0xE9;
            Assert.Equal(CiRobinHood.Hash(memory + 32, 1), CiRobinHood.Hash(memory + 8, 1));
            memory[8] = 0xA0;
            Assert.NotEqual(CiRobinHood.Hash(memory + 32, 1), CiRobinHood.Hash(memory + 8, 1));
        }
    }

    [Fact]
    public unsafe void EqualityIsStrnicmpS()
    {
        fixed (byte* memory = new byte[64])
        {
            var a = Text(memory, 0, "File.TXT");
            Assert.True(CiRobinHood.EqualsCaseInsensitive(a, Text(memory, 16, "file.txt"), 8));
            Assert.True(CiRobinHood.EqualsCaseInsensitive(a, Text(memory, 16, "FILE.TXT"), 8));
            Assert.False(CiRobinHood.EqualsCaseInsensitive(a, Text(memory, 16, "file.txs"), 8));
            Assert.False(CiRobinHood.EqualsCaseInsensitive(a, Text(memory, 16, "file.tx"), 8)); // the shorter has a zero where the other has t
            Assert.True(CiRobinHood.EqualsCaseInsensitive(a, a, 8));
            // A zero in both at the same place ends the comparison as equal, whatever follows; a zero in one where the other goes on makes them differ.
            var b = Text(memory, 0, "ab\0cd");
            Assert.True(CiRobinHood.EqualsCaseInsensitive(b, Text(memory, 16, "AB\0XY"), 5));
            Assert.False(CiRobinHood.EqualsCaseInsensitive(Text(memory, 8, "abcde"), Text(memory, 16, "AB\0XY"), 5));
            Assert.True(CiRobinHood.EqualsCaseInsensitive(Text(memory, 0, "ab\0cd"), Text(memory, 16, "AB\0"), 3));
            // The bytes above the letters are compared as they are.
            memory[0] = 0xE9; memory[16] = 0xC9;
            Assert.False(CiRobinHood.EqualsCaseInsensitive(memory, memory + 16, 1));
            memory[16] = 0xE9;
            Assert.True(CiRobinHood.EqualsCaseInsensitive(memory, memory + 16, 1));
        }
    }

    [Fact]
    public unsafe void TheWalkFindsABucketAlongTheProbeLengthsWithItsTextInsideOrBehindAPointer()
    {
        fixed (byte* memory = new byte[0x400])
        {
            var buckets = memory + 0x100; // 8 buckets of 0x30
            byte* key = Text(memory, 0, "Hello");
            var place = (int)(7 & (int)CiRobinHood.Hash(key, 5));
            var first = buckets + place * 0x30;
            first[4] = 1;
            *(long*)(first + 0x18) = 5;
            *(long*)(first + 0x20) = 15;                         // inside the bucket
            Text(first + 0x08, 0, "HELLO");
            var second = first + 0x30;                           // a longer string behind a pointer, probe length 2
            second[4] = 2;
            *(long*)(second + 0x18) = 12;
            *(long*)(second + 0x20) = 31;

            Assert.Equal((nint)first, (nint)CiRobinHood.Probe(buckets, 7, key, 5, out var unreadable));
            Assert.False(unreadable);
            Assert.Equal((nint)first, (nint)CiRobinHood.Probe(buckets, 7, Text(memory + 0x60, 0, "hELlO"), 5, out _));
            // A longer key with the same home lands on the second bucket: the first is of another length, the second holds its text behind a pointer.
            string longKey = "";
            for (var c = 'a'; c <= 'z'; c++)
            {
                longKey = "hello, worl" + c;
                if ((7 & (int)CiRobinHood.Hash(Text(memory + 0x60, 0, longKey), 12)) == place) break;
            }
            var longText = Text(memory + 0x40, 0, longKey.ToUpperInvariant());
            *(byte**)(second + 0x08) = longText;
            Assert.Equal((nint)second, (nint)CiRobinHood.Probe(buckets, 7, Text(memory + 0x60, 0, longKey), 12, out _));
            Assert.Equal((nint)second, (nint)CiRobinHood.Probe(buckets, 7, Text(memory + 0x60, 0, longKey.ToUpperInvariant()), 12, out _));
            Assert.True(CiRobinHood.Probe(buckets, 7, Text(memory + 0x60, 0, longKey), 13, out _) == null);
            Assert.True(CiRobinHood.Probe(buckets, 7, Text(memory + 0x60, 0, "jello"), 5, out _) == null);
            // A bucket of the right length with no text to read: the game's own find is asked.
            *(byte**)(second + 0x08) = null;
            Assert.True(CiRobinHood.Probe(buckets, 7, Text(memory + 0x60, 0, longKey), 12, out unreadable) == null);
            Assert.True(unreadable);
        }
    }
}
