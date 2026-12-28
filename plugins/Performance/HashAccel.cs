using System.Numerics;
using System.Runtime.CompilerServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Two of the game's hashes, each replaced as a whole. The streaming MurmurHash3 takes whole blocks four at a time,
/// so that their multiplications run independently of each other; MD5's block transform (RFC 1321) reads its sixteen
/// words at once instead of byte by byte. A finalized MD5 context (the byte at +0x68) is left to the game's own
/// transform, which asserts on it.
/// </summary>
internal sealed unsafe class HashAccel
{
    [Function(CallingConventions.Microsoft)] internal delegate void MurmurFn(uint* hash, uint* carry, byte* data, int length);
    [Function(CallingConventions.Microsoft)] internal delegate void Md5Fn(byte* context, byte* block);

    private const int Finalized = 0x68;
    private IHook<MurmurFn>? _murmur;
    private IHook<Md5Fn>? _md5;

    /// <summary>Installs the two hashes, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the streaming MurmurHash3", () => _murmur = Patches.Hook<MurmurFn>(Sig.Find(Signatures.MurmurHash3Stream), Murmur));
        Part.Try(log, "MD5's block transform", () => _md5 = Patches.Hook<Md5Fn>(Sig.Find(Signatures.Md5Transform), Md5));
    }

    // Nothing comes of a length that is not above 0: the game's own would read past the data for a negative one.
    private void Murmur(uint* hash, uint* carry, byte* data, int length)
    {
        if (length > 0) Update(hash, carry, data, length);
    }

    private void Md5(byte* context, byte* block)
    {
        if (context[Finalized] != 0) _md5!.OriginalFunction(context, block);
        else Transform((uint*)context, block);
    }

    /// <summary>A block of MurmurHash3 (x86_32) mixed: its two multiplications and the rotation between them.</summary>
    private static uint Mixed(uint k) => unchecked(BitOperations.RotateLeft(k * 0xCC9E2D51, 15) * 0x1B873593);

    /// <summary>A mixed block into the running hash, the game's constants folded into the standard step.</summary>
    private static uint Body(uint h, uint k) => unchecked(BitOperations.RotateLeft(h ^ k, 13) * 5 + 0xE6546B64);

    /// <summary>
    /// More data into a running MurmurHash3: the hash at <paramref name="hash"/> and the partial block at
    /// <paramref name="carry"/> (its low two bits say how many bytes it holds; the bytes sit above them, the newest
    /// highest). The partial block is filled first, then whole blocks are mixed in, then what is left (under four
    /// bytes) goes into the partial block, as the game's own does it.
    /// </summary>
    internal static void Update(uint* hash, uint* carry, byte* data, int length)
    {
        var h = *hash;
        var c = *carry;
        var n = c & 3;
        var p = data;

        var fill = (4 - n) & 3;
        if (fill != 0 && fill <= (uint)length)
        {
            length -= (int)fill;
            do
            {
                c = (uint)*p++ << 24 | c >> 8;
                if (++n == 4)
                {
                    h = Body(h, Mixed(c));
                    n = 0;
                }
            } while (--fill != 0);
        }

        // Whole blocks, four at a time: their blocks are all mixed before any reaches the hash, so the multiplications
        // do not wait for each other.
        var end = p + (length & ~3);
        while (p + 16 <= end)
        {
            var k0 = Mixed(*(uint*)p);
            var k1 = Mixed(*(uint*)(p + 4));
            var k2 = Mixed(*(uint*)(p + 8));
            var k3 = Mixed(*(uint*)(p + 12));
            h = Body(Body(Body(Body(h, k0), k1), k2), k3);
            p += 16;
        }
        for (; p < end; p += 4) h = Body(h, Mixed(*(uint*)p));

        length &= 3;
        while (length-- != 0)
        {
            c = (uint)*p++ << 24 | c >> 8;
            if (++n == 4)
            {
                h = Body(h, Mixed(c));
                n = 0;
            }
        }
        *hash = h;
        *carry = (c & 0xFFFFFF00) | n;
    }

    // RFC 1321: the constant of each of the 64 steps, floor(2^32 * |sin(i + 1)|).
    private static readonly uint[] K =
    [
        0xD76AA478, 0xE8C7B756, 0x242070DB, 0xC1BDCEEE, 0xF57C0FAF, 0x4787C62A, 0xA8304613, 0xFD469501,
        0x698098D8, 0x8B44F7AF, 0xFFFF5BB1, 0x895CD7BE, 0x6B901122, 0xFD987193, 0xA679438E, 0x49B40821,
        0xF61E2562, 0xC040B340, 0x265E5A51, 0xE9B6C7AA, 0xD62F105D, 0x02441453, 0xD8A1E681, 0xE7D3FBC8,
        0x21E1CDE6, 0xC33707D6, 0xF4D50D87, 0x455A14ED, 0xA9E3E905, 0xFCEFA3F8, 0x676F02D9, 0x8D2A4C8A,
        0xFFFA3942, 0x8771F681, 0x6D9D6122, 0xFDE5380C, 0xA4BEEA44, 0x4BDECFA9, 0xF6BB4B60, 0xBEBFBC70,
        0x289B7EC6, 0xEAA127FA, 0xD4EF3085, 0x04881D05, 0xD9D4D039, 0xE6DB99E5, 0x1FA27CF8, 0xC4AC5665,
        0xF4292244, 0x432AFF97, 0xAB9423A7, 0xFC93A039, 0x655B59C3, 0x8F0CCC92, 0xFFEFF47D, 0x85845DD1,
        0x6FA87E4F, 0xFE2CE6E0, 0xA3014314, 0x4E0811A1, 0xF7537E82, 0xBD3AF235, 0x2AD7D2BB, 0xEB86D391,
    ];
    private static ReadOnlySpan<uint> Shift1 => [7, 12, 17, 22];
    private static ReadOnlySpan<uint> Shift2 => [5, 9, 14, 20];
    private static ReadOnlySpan<uint> Shift3 => [4, 11, 16, 23];
    private static ReadOnlySpan<uint> Shift4 => [6, 10, 15, 21];

    /// <summary>
    /// One 64-byte block into MD5's state (the four words at <paramref name="state"/>): the RFC 1321 transform, its
    /// sixteen words read little-endian at once, and the result added to the state as the game does.
    /// </summary>
    internal static void Transform(uint* state, byte* block)
    {
        Span<uint> x = stackalloc uint[16];
        for (var i = 0; i < 16; i++) x[i] = Unsafe.ReadUnaligned<uint>(block + 4 * i);

        var a = state[0];
        var b = state[1];
        var c = state[2];
        var d = state[3];
        var (a0, b0, c0, d0) = (a, b, c, d);

        for (var i = 0; i < 16; i++) Step(x, (b & c) | (~b & d), i, Shift1[i & 3], K[i], ref a, ref b, ref c, ref d);
        for (var i = 0; i < 16; i++) Step(x, (d & b) | (~d & c), 5 * i + 1, Shift2[i & 3], K[16 + i], ref a, ref b, ref c, ref d);
        for (var i = 0; i < 16; i++) Step(x, b ^ c ^ d, 3 * i + 5, Shift3[i & 3], K[32 + i], ref a, ref b, ref c, ref d);
        for (var i = 0; i < 16; i++) Step(x, c ^ (b | ~d), 7 * i, Shift4[i & 3], K[48 + i], ref a, ref b, ref c, ref d);

        state[0] = a + a0;
        state[1] = b + b0;
        state[2] = c + c0;
        state[3] = d + d0;
    }

    /// <summary>One step: the block's word g (by its low four bits) enters a, and the four move on by one.</summary>
    private static void Step(ReadOnlySpan<uint> x, uint f, int g, uint shift, uint k, ref uint a, ref uint b, ref uint c, ref uint d)
    {
        var t = d;
        d = c;
        c = b;
        b = unchecked(b + BitOperations.RotateLeft(unchecked(a + f + x[g & 15] + k), (int)shift));
        a = t;
    }
}
