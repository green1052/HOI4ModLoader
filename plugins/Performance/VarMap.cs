using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A variable map is a Robin-Hood hash map of 48-byte buckets over the variables' names. Its own Find hashes the name,
/// then walks from the name's place while the buckets' probe lengths hold, comparing each name's length and then its
/// bytes through a call. Find, HasVar and GetVar are answered by one probe instead: FNV-1a over the name, the length
/// first, then the bytes of a name read straight from its bucket or from its heap buffer.
/// </summary>
internal static unsafe class VarMap
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint map, nint outIterator, nint key);
    [Function(CallingConventions.Microsoft)] internal delegate byte HasVarFn(nint vmap, nint key);
    [Function(CallingConventions.Microsoft)] internal delegate nint GetVarFn(nint vmap, nint @out, nint key, long fallback);

    internal const uint Basis = 0x811C9DC5, Prime = 0x01000193;
    internal const int Bucket = 0x30, MapAt = 0x10, NameLength = 0x18, NameCapacity = 0x20, Value = 0x28;

    private static IHook<FindFn>? _find;
    private static IHook<HasVarFn>? _has;
    private static IHook<GetVarFn>? _get;

    /// <summary>Installs each of the three on its own: what fails is logged and off.</summary>
    internal static void Install(Logger log)
    {
        Part.Try(log, "the variable map's find", () => _find = Patches.Hook<FindFn>(Sig.Find(Signatures.VarMapFind), Find));
        Part.Try(log, "the variable map's has-variable", () => _has = Patches.Hook<HasVarFn>(Sig.Find(Signatures.VarMapHasVar), Has));
        Part.Try(log, "the variable map's get-variable", () => _get = Patches.Hook<GetVarFn>(Sig.Find(Signatures.VarMapGetVar), Get));
    }

    // ---- the map ----
    // A bucket: its hash, a byte for how far it sits from its place, its name (a std::string: up to 15 bytes in the
    // bucket, else a pointer to the heap), then the name's length and capacity, and the variable's value at +0x28.
    // The map: its buckets at +8, its mask at +0x14, the longest drift at +0x18. A key: the name's bytes, and at +8
    // its length. The bucket after the longest drift a bucket may have is the end: its probe length is 0xFF.

    /// <summary>The hash of the <paramref name="length"/> bytes at <paramref name="text"/>: FNV-1a over them.</summary>
    internal static uint Hash(byte* text, int length)
    {
        var h = Basis;
        for (var i = 0; i < length; i++) { h ^= text[i]; h *= Prime; }
        return h;
    }

    /// <summary>
    /// The bucket holding the name at <paramref name="text"/> in the map, or 0. The first bucket is the one at the
    /// hash's place; the walk goes on while a bucket sits at least as far from its place as the walk has come.
    /// </summary>
    internal static nint Probe(nint map, byte* text, ulong length, uint hash)
    {
        if (map == 0) return 0;
        var buckets = *(nint*)(map + 8);
        var mask = *(int*)(map + 0x14);
        if (buckets == 0 || mask < 0) return 0;
        var bucket = buckets + (nint)(((long)mask & (long)(int)hash) * Bucket);
        uint psl = 1;
        var drift = *(byte*)(bucket + 4);
        if (drift < psl || drift == 0xFF) return 0;
        do
        {
            if (*(ulong*)(bucket + NameLength) == length)
            {
                if (length == 0) return bucket;
                var name = *(ulong*)(bucket + NameCapacity) > 15 ? *(byte**)(bucket + 8) : (byte*)(bucket + 8);
                if (new ReadOnlySpan<byte>(text, (int)length).SequenceEqual(new ReadOnlySpan<byte>(name, (int)length))) return bucket;
            }
            bucket += Bucket;
            psl++;
            drift = *(byte*)(bucket + 4);
        } while (psl <= drift && drift != 0xFF);
        return 0;
    }

    /// <summary>
    /// The bucket holding the key (<paramref name="text"/> and the length at <paramref name="length"/>) in the map:
    /// the length's low half is hashed when it is positive, the whole of it compared with a bucket's.
    /// </summary>
    internal static nint Lookup(nint map, byte* text, ulong length)
    {
        var bytes = (int)length;
        return Probe(map, text, length, bytes > 0 ? Hash(text, bytes) : Basis);
    }

    /// <summary>The map's end: the bucket after the last place a bucket may have drifted to.</summary>
    internal static nint End(nint map) => *(nint*)(map + 8) + (nint)((long)(int)(*(byte*)(map + 0x18) + 1 + *(int*)(map + 0x14)) * Bucket);

    // ---- what the game calls: each answers from the probe alone ----

    /// <summary>CVariableMap::Find(map, out iterator, key): the iterator is the bucket found, or the map's end.</summary>
    internal static nint Find(nint map, nint outIterator, nint key)
    {
        var hit = Lookup(map, *(byte**)key, *(ulong*)(key + 8));
        *(nint*)outIterator = hit != 0 ? hit : End(map);
        return outIterator;
    }

    /// <summary>CVariableMap::HasVar(variable map, key) -> whether there is such a variable.</summary>
    internal static byte Has(nint vmap, nint key) => Lookup(vmap + MapAt, *(byte**)key, *(ulong*)(key + 8)) != 0 ? (byte)1 : (byte)0;

    /// <summary>CVariableMap::GetVar(variable map, out value, key, fallback) -> out: the variable's value, or the fallback.</summary>
    internal static nint Get(nint vmap, nint @out, nint key, long fallback)
    {
        var hit = Lookup(vmap + MapAt, *(byte**)key, *(ulong*)(key + 8));
        *(long*)@out = hit != 0 ? *(long*)(hit + Value) : fallback;
        return @out;
    }
}
