using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The emplace of a Robin-Hood map with 160-byte buckets (the buckets at +8, the mask at +0x14, a bucket's probe
/// length at +4 and its key at +8) looks for the key first, one bucket after another while the probe length lasts.
/// Here that walk is made directly and a key that is there is answered at once with the bucket and "not inserted";
/// a key that is not there goes on to the game's own insert.
/// </summary>
internal sealed unsafe class Rh160Emplace
{
    [Function(CallingConventions.Microsoft)] internal delegate nint EmplaceFn(nint map, nint result, int hash, nint key);

    private const int Buckets = 0x08, Mask = 0x14, Psl = 4, Key = 8, Stride = 0xA0;
    private IHook<EmplaceFn>? _emplace;

    internal void Install(Logger log)
    {
        Part.Try(log, "the 160-byte Robin-Hood map's emplace", () => _emplace = Patches.Hook<EmplaceFn>(Sig.Find(Signatures.Rh160Emplace), Emplace));
    }

    private nint Emplace(nint map, nint result, int hash, nint key)
    {
        if (Found((byte*)map, hash, (ushort*)key, out var slot))
        {
            *(nint*)result = (nint)slot;
            *((byte*)result + 8) = 0;
            return result;
        }
        return _emplace!.OriginalFunction(map, result, hash, key);
    }

    /// <summary>
    /// Walks the buckets from the hash's place while each one's probe length allows: the bucket holding the key (a
    /// 16-bit word, compared with the 32-bit stored key), or false when the walk ends without it, when the map has no
    /// buckets, or when its mask is negative.
    /// </summary>
    internal static bool Found(byte* map, int hash, ushort* key, out byte* slot)
    {
        slot = null;
        var mask = *(int*)(map + Mask);
        var buckets = *(byte**)(map + Buckets);
        if (buckets == null || mask < 0) return false;
        var b = buckets + (nint)((long)mask & hash) * Stride;
        var psl = 1;
        if (b[Psl] < psl || b[Psl] == 0xFF) return false;
        var wanted = (uint)*key;
        do
        {
            if (*(uint*)(b + Key) == wanted)
            {
                slot = b;
                return true;
            }
            b += Stride;
            psl++;
        } while (psl <= b[Psl] && b[Psl] != 0xFF);
        return false;
    }
}
