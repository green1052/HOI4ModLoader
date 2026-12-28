using System.Numerics;
using System.Runtime.CompilerServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The hashes on paper: the streaming MurmurHash3 gives the hash and the partial block the game's own steps give,
/// however the data is split, and a whole number of blocks gives the textbook's; MD5's block transform gives the
/// RFC 1321 test vectors.
/// </summary>
public class HashAccelTests
{
    [Fact]
    public unsafe void WholeBlocksGiveTheTextbooksBodyAndLeaveThePartialBlockEmpty()
    {
        var data = new byte[4 * 1000];
        new Random(7).NextBytes(data);
        fixed (byte* p = data)
        {
            uint hash = 0, carry = 0;
            HashAccel.Update(&hash, &carry, p, data.Length);

            // The textbook: each little-endian block through its multiplications and rotation, then the hash's step.
            var h = 0u;
            for (var i = 0; i < data.Length; i += 4)
            {
                var k = Unsafe.ReadUnaligned<uint>(ref data[i]);
                k = unchecked(k * 0xCC9E2D51);
                k = BitOperations.RotateLeft(k, 15);
                k = unchecked(k * 0x1B873593);
                h ^= k;
                h = BitOperations.RotateLeft(h, 13);
                h = unchecked(h * 5 + 0xE6546B64);
            }
            Assert.Equal(h, hash);
            Assert.Equal(0u, carry);

            // In pieces of 31 bytes as well as at once: the same hash (the partial block spans the pieces).
            uint h4 = 0, c4 = 0;
            for (var i = 0; i < data.Length; i += 31) HashAccel.Update(&h4, &c4, p + i, Math.Min(31, data.Length - i));
            Assert.Equal(hash, h4);
            Assert.Equal(0u, c4 & 3);
        }
    }

    [Fact]
    public unsafe void AnySplitOfTheDataGivesWhatTheGamesOwnStepsGive()
    {
        var random = new Random(1234);
        var data = new byte[3000];
        random.NextBytes(data);
        fixed (byte* p = data)
            for (var round = 0; round < 300; round++)
            {
                // A partial block that holds up to three bytes already, with other bits above them as the game leaves them.
                var gameCarry = (uint)random.Next(4) | (round % 3 == 0 ? 0xA5A5A500u : 0u);
                var ourCarry = gameCarry;
                var gameHash = (uint)random.NextInt64(1, uint.MaxValue);
                var ourHash = gameHash;
                for (var at = 0; at < data.Length;)
                {
                    var length = Math.Min((int)random.NextInt64(1, 400), data.Length - at);
                    Game(ref gameHash, ref gameCarry, p + at, length);
                    HashAccel.Update(&ourHash, &ourCarry, p + at, length);
                    Assert.Equal(gameHash, ourHash);
                    Assert.Equal(gameCarry, ourCarry);
                    at += length;
                }
            }
    }

    [Fact]
    public unsafe void ALengthOfZeroChangesNothing()
    {
        var data = new byte[64];
        // A partial block with two bytes in it: two more would fill it, but none come.
        uint hash = 0x11223344, carry = 0x55667702;
        fixed (byte* p = data)
            HashAccel.Update(&hash, &carry, p, 0);
        Assert.Equal(0x11223344u, hash);
        Assert.Equal(0x55667702u, carry);
    }

    [Theory]
    [InlineData("", "d41d8cd98f00b204e9800998ecf8427e")]
    [InlineData("a", "0cc175b9c0f1b6a831c399e269772661")]
    [InlineData("abc", "900150983cd24fb0d6963f7d28e17f72")]
    [InlineData("message digest", "f96b697d7cb7938d525a2f31aaf161d0")]
    [InlineData("abcdefghijklmnopqrstuvwxyz", "c3fcd3d76192e4007dfb496cca67e13b")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", "d174ab98d277d9f5a5611c2c9f419d9f")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345678901234567890", "57edf4a22be3c955ac49da2e2107b67a")]
    public unsafe void TheBlockTransformGivesRfc1321sDigests(string text, string digest)
    {
        var message = System.Text.Encoding.ASCII.GetBytes(text);
        // The message, then 0x80, zeros, and its length in bits as eight little-endian bytes: whole 64-byte blocks
        // (a message of 56 bytes or more past a block's start needs one more for the length).
        var padded = new byte[(message.Length + 9 + 63) / 64 * 64];
        message.CopyTo(padded, 0);
        padded[message.Length] = 0x80;
        BitConverter.TryWriteBytes(padded.AsSpan(padded.Length - 8), (ulong)(message.Length * 8L));
        uint* state = stackalloc uint[4] { 0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476 };
        fixed (byte* block = padded)
            for (var offset = 0; offset < padded.Length; offset += 64)
                HashAccel.Transform(state, block + offset);
        Assert.Equal(digest, Convert.ToHexString(new ReadOnlySpan<byte>((byte*)state, 16)).ToLowerInvariant());
    }

    /// <summary>
    /// The game's own update, step for step as its code has it: the partial block filled first, whole blocks, then the
    /// rest, each block mixed with the constants as the compiler folded them for it.
    /// </summary>
    private static unsafe void Game(ref uint hash, ref uint carry, byte* data, int length)
    {
        var h = hash;
        var c = carry;
        var n = (int)(c & 3);
        var p = data;
        var need = (4 - n) & 3;
        if (need != 0 && need <= length)
        {
            length -= need;
            do
            {
                c = (uint)*p++ << 24 | c >> 8;
                if (++n == 4)
                {
                    h = GameBody(h, GameBlock(c));
                    n = 0;
                }
            } while (--need != 0);
        }
        var blocks = (length + (length < 0 ? 3 : 0)) & ~3;
        var end = p + blocks;
        if (end > p)
            do
            {
                h = GameBody(h, GameBlock(*(uint*)p));
                p += 4;
            } while (p < end);
        length -= blocks;
        while (length != 0)
        {
            c = (uint)*p++ << 24 | c >> 8;
            if (++n == 4)
            {
                h = GameBody(h, GameBlock(c));
                n = 0;
            }
            length--;
        }
        hash = h;
        carry = (c & 0xFFFFFF00) | (uint)n;
    }

    private static uint GameBlock(uint k) => unchecked(BitOperations.RotateLeft(k * 0xCC9E2D51, 15) * 0x1B873593);

    // (rotl(h ^ k, 13) + 0xFADDAF14) * 5, which is rotl(h ^ k, 13) * 5 + 0xE6546B64.
    private static uint GameBody(uint h, uint k) => unchecked((BitOperations.RotateLeft(h ^ k, 13) + 0xFADDAF14) * 5);
}
