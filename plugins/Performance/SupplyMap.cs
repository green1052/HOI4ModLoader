using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The supply's maps of 24-byte buckets (a hash, a probe length, a 4-byte key and an 8-byte value) and the making of
/// an entry in them. The game looks for the key from the hash's place on while a bucket's probe length lets it be
/// further on, then puts a new entry into the empty bucket it stopped at, or shifts that bucket's entry one on when
/// the next is free, and grows the map when its load is too high or a probe too long. The same is done here for the
/// look, the empty bucket and the one shift; anything longer is the game's own.
/// </summary>
internal sealed unsafe class SupplyMap
{
    [Function(CallingConventions.Microsoft)] internal delegate byte* EmplaceFn(byte* map, byte* result, uint hash, int* key, long* value);
    /// <summary>The local hubs' list of 4-byte entries (its data, its room, its size, its allocator): push_back(list, value) -> the new place.</summary>
    [Function(CallingConventions.Microsoft)] internal delegate int* PushFn(byte* list, int* value);

    internal const int Bucket = 0x18, Size = 0x0C, Room = 8;

    // How the map's insertion begins (its frame, then the hash and the mask sign-extended): it is found through the memo lookup, which has many twins.
    private static readonly byte[] Prologue = [0x48, 0x89, 0x5C, 0x24, 0x10, 0x48, 0x89, 0x74, 0x24, 0x18, 0x55, 0x57, 0x41, 0x56, 0x48, 0x8B, 0xEC, 0x48, 0x83, 0xEC, 0x60, 0x48, 0x8B, 0xD9, 0x4D, 0x63, 0xF0, 0x48, 0x63, 0x49, 0x14];
    // The push's own beginning (every int32 list's), and the call both supply searches make after storing a hub's province (lea rcx,[r14+148h] ... call).
    private static readonly byte[] PushPrologue = [0x48, 0x89, 0x6C, 0x24, 0x18, 0x48, 0x89, 0x74, 0x24, 0x20, 0x41, 0x56, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x63, 0x41, 0x0C, 0x48, 0x8B, 0xF1, 0x8B, 0x49, 0x08, 0x4C, 0x8B, 0xF2, 0x3B, 0xC1];
    private static readonly byte[] PushCall = [0x49, 0x8D, 0x8E, 0x48, 0x01, 0, 0, 0x44, 0x89, 0x85, 0x70, 0x01, 0, 0, 0x48, 0x8D, 0x95, 0x70, 0x01, 0, 0, 0xE8];

    private IHook<EmplaceFn>? _hook;
    private IHook<PushFn>? _push;

    internal void Install(Logger log)
    {
        Part.Try(log, "the supply maps' insertion", () => _hook = Patches.Hook<EmplaceFn>(EmplaceOf(Image.Game), Emplace));
        Part.Try(log, "the supply list's end", () => _push = Patches.Hook<PushFn>(PushOf(Image.Game), Push));
    }

    /// <summary>The map's insertion in <paramref name="image"/>: the first call of the memo lookup, beginning as expected (its shape has many twins).</summary>
    internal static nint EmplaceOf(Image image)
    {
        var at = (byte*)image.FindAll(Signatures.SupplyMemoLookup, 1)[0];
        if (at[0x87] != 0xE8) throw new InvalidOperationException("the memo lookup does not call its map's insertion at +87");
        var found = at + 0x87 + 5 + *(int*)(at + 0x88);
        if (!new ReadOnlySpan<byte>(found, Prologue.Length).SequenceEqual(Prologue)) throw new InvalidOperationException("the map's insertion does not begin as expected");
        return (nint)found;
    }

    /// <summary>The local hubs' list's push in <paramref name="image"/>: what both supply searches call, beginning as expected.</summary>
    internal static nint PushOf(Image image)
    {
        nint found = 0;
        foreach (var search in image.FindAll(Signatures.SupplySearch, 2))
        {
            var i = new ReadOnlySpan<byte>((byte*)search, 0x1500).IndexOf<byte>(PushCall);
            if (i < 0) throw new InvalidOperationException("a supply search does not call its list's push as expected");
            var call = (byte*)search + i + PushCall.Length - 1;
            var target = (nint)(call + 5 + *(int*)(call + 1));
            if (!new ReadOnlySpan<byte>((byte*)target, PushPrologue.Length).SequenceEqual(PushPrologue)) throw new InvalidOperationException("the list's push does not begin as expected");
            if (found != 0 && found != target) throw new InvalidOperationException("the two supply searches push into different functions");
            found = target;
        }
        return found;
    }

    private int* Push(byte* list, int* value) => TryPush(list, value, out var place) ? place : _push!.OriginalFunction(list, value);

    /// <summary>The value goes to the end of the list when it has room for one more; false when the list is full, which is the game's own.</summary>
    internal static bool TryPush(byte* list, int* value, out int* place)
    {
        place = null;
        var size = *(int*)(list + Size);
        if (size == *(int*)(list + Room)) return false;
        place = *(int**)list + size;
        *place = *value;
        *(int*)(list + Size) = size + 1;
        return true;
    }

    private byte* Emplace(byte* map, byte* result, uint hash, int* key, long* value) =>
        TryEmplace(map, result, hash, key, value) ? result : _hook!.OriginalFunction(map, result, hash, key, value);

    /// <summary>
    /// The map's entry for the key, found or made: false when the map has to grow or more than one entry would have
    /// to move, which is the game's own. The load is the game's, (size + 1) over the bucket count in single precision.
    /// </summary>
    internal static bool TryEmplace(byte* map, byte* result, uint hash, int* key, long* value)
    {
        var bucket = *(byte**)(map + 8) + (*(int*)(map + 0x14) & (int)hash) * Bucket;
        byte probe = 1;
        while (bucket[4] >= probe)
        {
            if (*(int*)(bucket + 8) == *key) return Found(result, bucket, 0);
            bucket += Bucket;
            probe++;
        }
        if (probe > map[0x18] || (float)(*(int*)(map + 0x10) + 1) / *(int*)(map + 0x14) > *(float*)(map + 0x1C)) return false;
        var current = bucket[4];
        if (current != 0)
        {
            if (current == 0xFF || current >= map[0x18] || bucket[0x1C] != 0) return false;
            // The entry there moves on one place, one further from its own place.
            var next = bucket + Bucket;
            *(uint*)next = *(uint*)bucket;
            next[4] = (byte)(current + 1);
            *(long*)(next + 8) = *(long*)(bucket + 8);
            *(long*)(next + 16) = *(long*)(bucket + 16);
        }
        *(uint*)bucket = hash;
        bucket[4] = probe;
        *(int*)(bucket + 8) = *key;
        *(long*)(bucket + 16) = *value;
        *(int*)(map + 0x10) += 1;
        return Found(result, bucket, 1);
    }

    private static bool Found(byte* result, byte* bucket, byte inserted)
    {
        *(byte**)result = bucket;
        result[8] = inserted;
        return true;
    }
}
