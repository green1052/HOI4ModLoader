using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A variable map is a Robin-Hood hash map of 48-byte buckets over the variables' names. Its own Find hashes the name,
/// then walks from the name's place while the buckets' probe lengths hold, comparing each name's length and then its
/// bytes through a call. Find, HasVar and GetVar are answered by one probe instead: FNV-1a over the name, the length
/// first, then the bytes of a name read straight from its bucket or from its heap buffer. The write side (TryEmplace
/// and InsertOrGet) probes the same way and lets the game's own code insert only what is missing, noting where it
/// went while the map is the thread's temporary variable map.
/// </summary>
internal static unsafe class VarMap
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint map, nint outIterator, nint key);
    [Function(CallingConventions.Microsoft)] internal delegate byte HasVarFn(nint vmap, nint key);
    [Function(CallingConventions.Microsoft)] internal delegate nint GetVarFn(nint vmap, nint @out, nint key, long fallback);
    [Function(CallingConventions.Microsoft)] internal delegate nint TryEmplaceFn(nint map, nint outResult, uint hash, nint key, nint fallback);
    [Function(CallingConventions.Microsoft)] internal delegate nint InsertOrGetFn(nint vmap, nint key, long fallback);

    internal const uint Basis = 0x811C9DC5, Prime = 0x01000193;
    internal const int Bucket = 0x30, MapAt = 0x10, NameLength = 0x18, NameCapacity = 0x20, Value = 0x28;

    private static IHook<FindFn>? _find;
    private static IHook<HasVarFn>? _has;
    private static IHook<GetVarFn>? _get;
    internal static IHook<TryEmplaceFn>? _tryEmplace;
    internal static IHook<InsertOrGetFn>? _insertOrGet;

    /// <summary>Installs each of the three on its own: what fails is logged and off.</summary>
    internal static void Install(Logger log)
    {
        Part.Try(log, "the variable map's find", () => _find = Patches.Hook<FindFn>(Sig.Find(Signatures.VarMapFind), Find));
        Part.Try(log, "the variable map's has-variable", () => _has = Patches.Hook<HasVarFn>(Sig.Find(Signatures.VarMapHasVar), Has));
        Part.Try(log, "the variable map's get-variable", () => _get = Patches.Hook<GetVarFn>(Sig.Find(Signatures.VarMapGetVar), Get));
    }

    /// <summary>Installs the write side, the map's TryEmplace first: InsertOrGet's miss goes through its trampoline.</summary>
    internal static void InstallWrites(Logger log)
    {
        Part.Try(log, "the variable map's try-emplace", () => _tryEmplace = Patches.Hook<TryEmplaceFn>(Sig.Find(Signatures.VarMapTryEmplace), TryEmplace));
        Part.Try(log, "the variable map's insert-or-get", () => _insertOrGet = Patches.Hook<InsertOrGetFn>(Sig.Find(Signatures.VarMapInsertOrGet), InsertOrGet));
    }

    /// <summary>
    /// Installs the clear. The names' heap buffers go to the game's sized delete, which the clear's own code reaches
    /// through a name's destructor: that call is read from it.
    /// </summary>
    internal static void InstallClear(Logger log) => Part.Try(log, "the variable map's clear", () =>
    {
        var at = Sig.Find(Signatures.VarMapClear);
        byte* call = (byte*)at + 0x21;
        var destroy = (nint)(call + 5 + *(int*)(call + 1));
        call = (byte*)destroy + 0x3B;
        Delete = (delegate* unmanaged<nint, nuint, void>)(call + 5 + *(int*)(call + 1));
        _clear = Patches.Hook<ClearFn>(at, vmap => Clear(vmap, Delete));
    });

    [Function(CallingConventions.Microsoft)] internal delegate void ClearFn(nint vmap);
    internal static IHook<ClearFn>? _clear;
    /// <summary>The game's sized delete (a block, its bytes): where a name's heap buffer goes.</summary>
    internal static delegate* unmanaged<nint, nuint, void> Delete;

    // ---- the thread's temporary variable map ----

    /// <summary>How many places inserted into the thread's temporary map are remembered; beyond that the list is overflowed.</summary>
    internal const int MostTempSlots = 64;

    /// <summary>
    /// The thread's temporary variable map as it was taken (its buckets, mask and longest drift) and the places inserted
    /// into it since, at most 64. Only the temporary map's own writes are noted; anything else that may have changed it
    /// (a rehash, a write through a path that does not note, more than 64 inserts) marks it overflowed.
    /// </summary>
    internal sealed class TempVars
    {
        internal nint Map, Buckets;
        internal int Mask, Count;
        internal byte MaxPsl;
        internal bool Overflowed;
        internal readonly uint[] Slots = new uint[MostTempSlots];

        /// <summary>The list as taken again: no places yet, not overflowed, this layout.</summary>
        internal void Reset(nint buckets, int mask, byte longest)
        {
            Count = 0;
            Overflowed = false;
            Buckets = buckets;
            Mask = mask;
            MaxPsl = longest;
        }
    }

    [ThreadStatic] private static TempVars? _temp;

    /// <summary>The thread's temporary map, opened by whoever takes one (the game's AcquireTempVarMap) and read by the writes.</summary>
    internal static TempVars? Temp { get => _temp; set => _temp = value; }

    /// <summary>
    /// Notes that <paramref name="bucket"/> was inserted into the map: its place, when the map is the thread's temporary
    /// map and still laid out as it was taken; overflowed otherwise. Nothing when the thread has no temporary map.
    /// </summary>
    internal static void NoteInsert(nint map, nint bucket)
    {
        var temp = _temp;
        if (temp == null || map != temp.Map + MapAt) return;
        var buckets = *(nint*)(map + 8);
        if (bucket == 0 || buckets == 0 || buckets != temp.Buckets || *(int*)(map + 0x14) != temp.Mask || *(byte*)(map + 0x18) != temp.MaxPsl ||
            bucket < buckets || temp.Count >= MostTempSlots)
        {
            temp.Overflowed = true;
            return;
        }
        temp.Slots[temp.Count++] = (uint)((bucket - buckets) / Bucket);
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
    /// hash's place; the walk goes on while a bucket sits at least as far from its place as the walk has come. With
    /// <paramref name="hashFirst"/>, a bucket's own hash is compared first, and its name only when it is the same.
    /// </summary>
    internal static nint Probe(nint map, byte* text, ulong length, uint hash, bool hashFirst = false)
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
            if ((!hashFirst || *(uint*)bucket == hash) && *(ulong*)(bucket + NameLength) == length)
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

    // ---- the write side: what is there is found by the probe, only what is missing goes to the game's own insert ----

    /// <summary>
    /// The map's TryEmplace(map, out result, hash, key, fallback) -> result (the bucket, and whether it was inserted):
    /// a bucket that holds the key is found by the probe at the given hash; otherwise the game's own code inserts it,
    /// and the new bucket's place is noted.
    /// </summary>
    internal static nint TryEmplace(nint map, nint outResult, uint hash, nint key, nint fallback)
    {
        var hit = Probe(map, *(byte**)key, *(ulong*)(key + 8), hash);
        if (hit != 0)
        {
            *(nint*)outResult = hit;
            *(byte*)(outResult + 8) = 0;
            return outResult;
        }
        var result = _tryEmplace!.OriginalFunction(map, outResult, hash, key, fallback);
        if (result != 0 && *(byte*)(result + 8) != 0) NoteInsert(map, *(nint*)result);
        return result;
    }

    /// <summary>
    /// CVariableMap::InsertOrGet(variable map, key, fallback) -> the place of the variable's value (inserted with the
    /// fallback when missing): found by the probe when there, else the game's TryEmplace, which inserts and notes the place.
    /// </summary>
    internal static nint InsertOrGet(nint vmap, nint key, long fallback)
    {
        var map = vmap + MapAt;
        var text = *(byte**)key;
        var length = (int)*(ulong*)(key + 8);
        var hash = length > 0 ? Hash(text, length) : Basis;
        var hit = Probe(map, text, (ulong)length, hash);
        if (hit != 0) return hit + Value;
        if (_tryEmplace != null)
        {
            // The game's own result on the stack: the bucket, then a byte for whether it was inserted.
            var room = stackalloc byte[16];
            new Span<byte>(room, 16).Clear();
            _tryEmplace.OriginalFunction(map, (nint)room, hash, key, (nint)(&fallback));
            if (room[8] != 0) NoteInsert(map, *(nint*)room);
            return *(nint*)room + Value;
        }
        // Without the emplace's hook the game's own path inserts without a note: the temporary map cannot trust its list.
        if (_temp != null && _temp.Map == vmap) _temp.Overflowed = true;
        return _insertOrGet!.OriginalFunction(vmap, key, fallback);
    }

    // ---- the clear: the names are emptied where they are, their heap buffers freed through the game's delete ----

    /// <summary>
    /// CVariableMap::Clear(variable map): the count 0 first, then every bucket that holds a name (its probe length not 0
    /// or 0xFF) has its heap buffer freed and is emptied. While the map is the thread's temporary one, the places written
    /// into it since it was taken (and the run of names after each) go first, the game's own walk from the start does the rest.
    /// </summary>
    internal static void Clear(nint vmap, delegate* unmanaged<nint, nuint, void> delete)
    {
        var map = vmap + MapAt;
        var remaining = *(int*)(map + 0x10);
        var buckets = *(nint*)(map + 8);
        var mask = *(int*)(map + 0x14);
        var longest = *(byte*)(map + 0x18);
        var temp = _temp;
        if (remaining <= 0)
        {
            if (temp != null && temp.Map == vmap) temp.Reset(buckets, mask, longest);
            return;
        }
        *(int*)(map + 0x10) = 0;
        if (buckets == 0) return;
        if (temp != null && temp.Map == vmap)
        {
            var noted = temp.Count;
            var places = temp.Slots;
            // Only the places of a list that saw the layout it was taken in can be trusted to lead to names.
            var trusted = !temp.Overflowed && temp.Buckets == buckets && temp.Mask == mask && temp.MaxPsl == longest && mask >= 0;
            var slots = mask >= 0 ? (long)mask + 1 + longest : 0L;
            temp.Reset(buckets, mask, longest);
            if (trusted && noted > 0)
            {
                for (var i = 0; i < noted && remaining > 0; i++)
                {
                    if (places[i] >= slots) continue;
                    var s = (byte*)(buckets + places[i] * Bucket);
                    while (s[4] != 0 && s[4] != 0xFF)
                    {
                        Free(s, delete);
                        if (--remaining == 0) return;
                        s += Bucket;
                    }
                }
            }
        }
        for (var s = (byte*)buckets; ; s += Bucket)
        {
            if (s[4] == 0 || s[4] == 0xFF) continue;
            Free(s, delete);
            if (--remaining == 0) return;
        }
    }

    /// <summary>
    /// A bucket's name emptied: its heap buffer (a capacity above 15) freed through the delete with its bytes (the
    /// block before the name's when the buffer is 4096 bytes or more), then no name, room for 15, no probe length.
    /// </summary>
    private static void Free(byte* bucket, delegate* unmanaged<nint, nuint, void> delete)
    {
        var capacity = *(ulong*)(bucket + NameCapacity);
        if (capacity > 15)
        {
            var block = *(nint*)(bucket + 8);
            var bytes = capacity + 1;
            if (bytes >= 0x1000)
            {
                block = *(nint*)(block - 8);
                bytes += 0x27;
            }
            delete(block, (nuint)bytes);
        }
        *(ulong*)(bucket + NameLength) = 0;
        *(ulong*)(bucket + NameCapacity) = 15;
        *(byte*)(bucket + 8) = 0;
        bucket[4] = 0;
    }
}
