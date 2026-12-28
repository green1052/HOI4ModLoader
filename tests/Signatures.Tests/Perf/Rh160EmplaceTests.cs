using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The emplace's own walk of a 160-byte Robin-Hood map on paper: a key is found as far as the probe lengths reach, and no further.</summary>
public class Rh160EmplaceTests
{
    private const int Stride = 0xA0, Buckets = 0x08, Mask = 0x14;

    [Fact]
    public unsafe void AKeyIsFoundAlongTheProbeLengthsAndNotBeyondThem()
    {
        fixed (byte* memory = new byte[0x20 + 5 * Stride])
        {
            var map = memory;
            var buckets = memory + 0x20;
            *(byte**)(map + Buckets) = buckets;
            *(int*)(map + Mask) = 3;
            // Place 1 (hash 5): probe lengths 1 and 2, keys 0x11 and 0x12; place 3 is empty. A stored key with a high half (0xFFFF0013) never matches the 16-bit key.
            var b = buckets + Stride;
            b[4] = 1;
            *(uint*)(b + 8) = 0x11;
            b[Stride + 4] = 3;
            *(uint*)(b + Stride + 8) = 0x12;
            b[2 * Stride + 4] = 3;
            *(uint*)(b + 2 * Stride + 8) = 0xFFFF0013;
            ushort eleven = 0x11, twelve = 0x12, thirteen = 0x13, one = 1;

            Assert.True(Rh160Emplace.Found(map, 5, &eleven, out var slot));
            Assert.Equal((nint)b, (nint)slot);
            Assert.True(Rh160Emplace.Found(map, 5, &twelve, out slot));
            Assert.Equal((nint)(b + Stride), (nint)slot);
            Assert.False(Rh160Emplace.Found(map, 5, &thirteen, out slot)); // the third bucket's key has a high half, and then the walk ends
            Assert.True(slot == null);
            Assert.False(Rh160Emplace.Found(map, 3, &one, out _));         // an empty place
            Assert.True(Rh160Emplace.Found(map, 9, &eleven, out _));        // 9 lands on place 1 as 5 does (mask 3)

            // The same bucket reached with the hash's high bits: the mask is taken over the whole sign-extended hash.
            Assert.True(Rh160Emplace.Found(map, -3, &twelve, out _));

            *(int*)(map + Mask) = -1;
            Assert.False(Rh160Emplace.Found(map, 5, &eleven, out _));
            *(int*)(map + Mask) = 3;
            *(byte**)(map + Buckets) = null;
            Assert.False(Rh160Emplace.Found(map, 5, &eleven, out _));
        }
    }

    [Fact]
    public unsafe void AWalkEndsAtAnEmptyBucketWithoutLookingAtItsKey()
    {
        fixed (byte* memory = new byte[0x20 + 4 * Stride])
        {
            var map = memory;
            var buckets = memory + 0x20;
            *(byte**)(map + Buckets) = buckets;
            *(int*)(map + Mask) = 3;
            var b = buckets + 2 * Stride;
            b[4] = 1;
            *(uint*)(b + 8) = 7;
            b[Stride + 4] = 0;               // empty, though its key would match
            *(uint*)(b + Stride + 8) = 7;
            ushort seven = 7;
            Assert.True(Rh160Emplace.Found(map, 2, &seven, out var slot));
            Assert.Equal((nint)b, (nint)slot);
            b[4] = 0;                        // now the first is empty: the walk does not start
            Assert.False(Rh160Emplace.Found(map, 2, &seven, out _));
        }
    }
}
