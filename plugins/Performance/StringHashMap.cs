using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A string hash map's Find (the game's Hash61 map): the key's hash is remembered on the thread for the last 64
/// keys of up to 48 bytes, and the bucket's chain is walked here, the string of each entry (at its +0x10) compared
/// by length and bytes. An empty map, or no buckets, is the game's own function.
/// </summary>
internal sealed unsafe class StringHashMap
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint map, nint key);

    // The map: its capacity (+4) and its buckets (+8), each the head of a chain of nodes (+8 the next) whose first
    // word is the entry; the entry's string at +0x10. A string: its bytes (or the block holding them when the
    // capacity at +0x18 is above 15) and its length (+0x10).
    private const int Capacity = 4, Buckets = 8, Next = 8, EntryString = 0x10, StringLength = 0x10, StringCapacity = 0x18;
    private const int Places = 64, KeyRoom = 48;
    private const ulong Golden = 0x9E3779B97F4A7C15;

    /// <summary>A remembered key: its length plus one (0: empty), its hash, its first and last bytes, and its bytes.</summary>
    internal struct Place
    {
        internal uint Length, Hash, First, Last;
        internal fixed byte Key[KeyRoom];
    }

    [ThreadStatic] private static Place[]? _thread;

    private IHook<FindFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the string hash map's find", () =>
        _hook = Patches.Hook<FindFn>(Sig.Find(Signatures.StringHashMapFind), Find));

    private nint Find(nint map, nint key)
    {
        _thread ??= new Place[Places];
        return TryFind(map, key, _thread, out var found) ? found : _hook!.OriginalFunction(map, key);
    }

    /// <summary>
    /// The entry of <paramref name="key"/> in the map, or 0, in <paramref name="found"/>: false when the map has no
    /// capacity or no buckets, and the game's own function has to say.
    /// </summary>
    internal static bool TryFind(nint map, nint key, Place[] places, out nint found)
    {
        found = 0;
        var capacity = *(uint*)(map + Capacity);
        var buckets = *(nint*)(map + Buckets);
        if (capacity == 0 || buckets == 0 || key == 0) return false;
        var text = Text(key);
        if (text == null) return false;
        var hash = Hash(text, *(ulong*)(key + StringLength), places);
        // A power of two masks; anything else divides.
        var index = (capacity & (capacity - 1)) == 0 ? hash & (capacity - 1) : hash % capacity;
        for (var node = *(nint*)(buckets + (long)index * 8); node != 0; node = *(nint*)(node + Next))
        {
            var entry = *(nint*)node;
            var other = entry + EntryString;
            if (*(ulong*)(other + StringLength) != *(ulong*)(key + StringLength)) continue;
            if (*(ulong*)(other + StringLength) == 0) { found = entry; return true; }
            var otherText = Text(other);
            if (otherText != null && new ReadOnlySpan<byte>(otherText, (int)*(ulong*)(key + StringLength)).SequenceEqual(new ReadOnlySpan<byte>(text, (int)*(ulong*)(key + StringLength))))
            {
                found = entry;
                return true;
            }
        }
        return true;
    }

    /// <summary>Where a string's bytes are: behind a pointer when its capacity is above 15, else in the string itself.</summary>
    private static byte* Text(nint text) => *(ulong*)(text + StringCapacity) > 15 ? *(byte**)text : (byte*)text;

    /// <summary>
    /// The key's Hash61 (each byte, as signed, added and multiplied by 0x3D): for a key of up to 48 bytes remembered
    /// on the thread by its length and its first and last bytes, with its bytes compared.
    /// </summary>
    internal static uint Hash(byte* text, ulong length, Place[] places)
    {
        if (length > KeyRoom) return Hash61(text);
        uint first = 0, last = 0;
        if (length >= 8) { first = *(uint*)text; last = *(uint*)(text + length - 4); }
        else if (length >= 4) { first = *(uint*)text; last = text[length - 1]; }
        else if (length > 0) { first = text[0]; last = text[length - 1]; }
        var mix = (length * Golden) ^ ((ulong)first | ((ulong)last << 32));
        fixed (Place* place = places)
        {
            var p = place + (int)((mix * Golden) >> 58 & (Places - 1));
            var wanted = (uint)length + 1;
            if (p->Length == wanted && p->First == first && p->Last == last && new ReadOnlySpan<byte>(text, (int)length).SequenceEqual(new ReadOnlySpan<byte>(p->Key, (int)length)))
                return p->Hash;
            var hash = Hash61(text);
            p->Length = wanted;
            p->Hash = hash;
            p->First = first;
            p->Last = last;
            if (length > 0) new ReadOnlySpan<byte>(text, (int)length).CopyTo(new Span<byte>(p->Key, (int)length));
            return hash;
        }
    }

    /// <summary>The game's hash of a zero-ended string: each byte, as signed, added and the sum multiplied by 0x3D.</summary>
    private static uint Hash61(byte* text)
    {
        uint hash = 0;
        for (var p = text; *p != 0; p++) hash = unchecked((hash + (uint)*(sbyte*)p) * 0x3D);
        return hash;
    }
}
