using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The find in a Robin-Hood map of 24-byte buckets keyed by two 32-bit words (the buckets at +8, the mask at +0x14,
/// a bucket's probe length at +4 and its key at +8, its value at +0x10) hashes the pair, walks from the hash's place
/// while the probe lengths last and gives the value's place, or nothing. Here that walk is made directly.
/// </summary>
internal sealed unsafe class Pair64Find
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint map, uint* key);

    private const int Buckets = 0x08, Mask = 0x14, Psl = 4, Key = 8, Value = 0x10, Stride = 0x18;
    private IHook<FindFn>? _find;

    internal void Install(Logger log)
    {
        Part.Try(log, "the pair-keyed Robin-Hood map's find", () => _find = Patches.Hook<FindFn>(Sig.Find(Signatures.Pair64Find), Find));
    }

    private nint Find(nint map, uint* key) => (nint)Probe((byte*)map, key[0], key[1]);

    /// <summary>
    /// The place of the value of the pair's bucket, or null: the bucket's key is the second word above the first, and
    /// the hash takes the first above the second, by 0x49631A45, the product's two halves (each as a signed 32-bit
    /// word) exclusive-ored and masked.
    /// </summary>
    internal static byte* Probe(byte* map, uint first, uint second)
    {
        if (map == null) return null;
        var buckets = *(byte**)(map + Buckets);
        if (buckets == null) return null;
        var mask = *(int*)(map + Mask);
        if (mask < 0) return null;
        var key = (ulong)first | ((ulong)second << 32);
        var index = Place(first, second, mask);
        var b = buckets + index * Stride;
        var psl = 1u;
        if (b[Psl] >= psl && b[Psl] != 0xFF)
        {
            do
            {
                if (*(ulong*)(b + Key) == key) return b + Value;
                b += Stride;
                psl++;
            } while (psl <= b[Psl] && b[Psl] != 0xFF);
        }
        return null;
    }

    /// <summary>The pair's place in the map: the first word above the second, times 0x49631A45, the product's halves as signed words exclusive-ored, masked.</summary>
    internal static int Place(uint first, uint second, int mask)
    {
        var product = unchecked((((ulong)first << 32) | second) * 0x49631A45UL);
        return (int)((((long)(int)(uint)(product >> 32)) ^ ((long)(int)(uint)product)) & mask);
    }
}
