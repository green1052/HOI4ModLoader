using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The find of a string, without regard to case, in a Robin-Hood map of 48-byte buckets holding strings (the buckets
/// at +8, the mask at +0x14, the most probes at +0x18, a bucket's probe length at +4, its string's length at +0x18,
/// capacity at +0x20 and text at +8 or behind a pointer there) hashes the lowercased bytes in FNV-1a and compares
/// each bucket with the C runtime's strnicmp. Here the hash and the ASCII compare are made directly; the iterator
/// is the bucket found, or the end of the range (one past the mask and the most probes). When the runtime's locale
/// was changed from C the game's own find runs.
/// </summary>
internal sealed unsafe class CiRobinHood
{
    [Function(CallingConventions.Microsoft)] internal delegate nint LookupFn(nint table, nint outIterator, nint keyView);

    private const int Buckets = 0x08, Mask = 0x14, Most = 0x18, Psl = 4, Stride = 0x30, Text = 0x08, Length = 0x18, Capacity = 0x20;
    private static int* _localeChanged;
    private IHook<LookupFn>? _lookup;

    internal void Install(Logger log)
    {
        Part.Try(log, "the case-insensitive Robin-Hood lookup", () =>
        {
            var at = Sig.Find(Signatures.CiRobinHood);
            // The one call is the view compare; its one call is the runtime's strnicmp, whose first instruction after the frame
            // compares the locale-changed flag with 0.
            var compare = Callee(at, 0xCF);
            var strnicmp = Callee(compare, 0x23);
            var check = (byte*)strnicmp + 4;
            if (check[0] != 0x83 || check[1] != 0x3D || check[6] != 0x00) throw new InvalidOperationException("the locale flag is not where it was expected");
            _localeChanged = (int*)(check + 7 + *(int*)(check + 2));
            _lookup = Patches.Hook<LookupFn>(at, Lookup);
        });
    }

    private static nint Callee(nint at, int offset)
    {
        var call = (byte*)at + offset;
        if (*call != 0xE8) throw new InvalidOperationException($"the call at +{offset:X} is not where it was expected");
        return (nint)(call + 5 + *(int*)(call + 1));
    }

    private nint Lookup(nint table, nint outIterator, nint keyView)
    {
        if (Volatile.Read(ref *_localeChanged) != 0) return _lookup!.OriginalFunction(table, outIterator, keyView);
        var key = *(byte**)(keyView + 0);
        var length = *(long*)(keyView + 8);
        if (key == null || (ulong)length > 0x7FFFFFFF) return _lookup!.OriginalFunction(table, outIterator, keyView);
        var buckets = *(byte**)(table + Buckets);
        var mask = *(int*)(table + Mask);
        if (buckets == null || mask < 0) return _lookup!.OriginalFunction(table, outIterator, keyView);
        var bucket = Probe(buckets, mask, key, length, out var unreadable);
        if (unreadable) return _lookup!.OriginalFunction(table, outIterator, keyView);
        var end = buckets + (nint)(mask + *(byte*)(table + Most) + 1) * Stride;
        *(nint*)outIterator = (nint)(bucket != null ? bucket : end);
        return outIterator;
    }

    /// <summary>FNV-1a over the bytes with the ASCII letters lowercased.</summary>
    internal static uint Hash(byte* key, long length)
    {
        var hash = 0x811C9DC5u;
        for (var i = 0; i < length; i++) hash = (hash ^ Lower(key[i])) * 0x01000193u;
        return hash;
    }

    /// <summary>
    /// Whether the first <paramref name="n"/> bytes of two strings are equal without regard to case (ASCII letters), as
    /// strnicmp sees it: a zero in the first ends the comparison, a zero in one but not the other makes them differ.
    /// </summary>
    internal static bool EqualsCaseInsensitive(byte* a, byte* b, long n)
    {
        for (var i = 0; i < n; i++)
        {
            var c1 = Lower(a[i]);
            var c2 = Lower(b[i]);
            if (c1 != c2) return false;
            if (c1 == 0) return true;
        }
        return true;
    }

    /// <summary>
    /// The bucket holding the string (the probe walk from the hash's place while the probe lengths last, a bucket's
    /// text behind a pointer when its capacity is above 15), or null; <paramref name="unreadable"/> when a bucket
    /// of the right length has no text to read.
    /// </summary>
    internal static byte* Probe(byte* buckets, int mask, byte* key, long length, out bool unreadable)
    {
        unreadable = false;
        var b = buckets + (nint)((long)mask & (int)Hash(key, length)) * Stride;
        var psl = 1u;
        if (b[Psl] >= psl && b[Psl] != 0xFF)
        {
            do
            {
                if (*(long*)(b + Length) == length)
                {
                    var capacity = *(long*)(b + Capacity);
                    var text = capacity > 0xF ? *(byte**)(b + Text) : b + Text;
                    if (text == null)
                    {
                        unreadable = true;
                        return null;
                    }
                    if (EqualsCaseInsensitive(key, text, length)) return b;
                }
                b += Stride;
                psl++;
            } while (psl <= b[Psl] && b[Psl] != 0xFF);
        }
        return null;
    }

    private static uint Lower(byte c) => c - 0x41u <= 0x19 ? (uint)(c + 0x20) : c;
}
