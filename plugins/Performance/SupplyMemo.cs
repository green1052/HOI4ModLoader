using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
// The supply search's name of the 24-byte maps' insertion.
using unsafe Emplace24Fn = delegate* unmanaged<byte*, byte*, uint, int*, long*, byte*>;

namespace Performance;

/// <summary>
/// A province's distance to the supply nodes of a country. The game has its memo map make the province's entry with a
/// sentinel, then walks the province's (node, country) pairs for the least of a node's own distance plus the province's
/// distance to the node's province, and keeps that in the entry. Here the map is only read for a province that is in
/// it, and only asked to make one that is not. While a country's non-local routes are worked out, the map is not
/// asked at all: the thread keeps every province's value itself (<see cref="Memo"/>).
/// </summary>
internal sealed unsafe partial class SupplyMemo
{
    [Function(CallingConventions.Microsoft)] internal delegate long* LookupFn(byte* system, long* result, int province, uint* tag, byte* map);

    /// <summary>What an entry holds until its distance is worked out, and when the province has no node for the country.</summary>
    internal const long Sentinel = -100000, Most = 0x53E2D620FB40;
    internal const int Bucket = 0x18;
    private const int Record = 0xD8, Node = 0xE8;

    /// <summary>What the two maps' TryEmplace hands back: the bucket it found or filled, and whether it filled it.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Emplaced { [FieldOffset(0)] internal byte* Bucket; [FieldOffset(8)] internal byte Inserted; }

    private static JitLayout _game = null!;
    private byte** _state;
    private delegate* unmanaged<byte*, long*, int, long*> _provinceDistance;
    private long* _multiplier;
    private Emplace24Fn _emplace;
    private IHook<LookupFn>? _hook;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the supply memo", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the supply memo's lookup", () =>
        {
            var at = (byte*)Sig.Find(Signatures.SupplyMemoLookup);
            // The map's insertion is the first call; the province's distance is the one after mov rcx,rax.
            _emplace = (Emplace24Fn)Called(at, 0x87, []);
            _provinceDistance = (delegate* unmanaged<byte*, long*, int, long*>)Called(at, 0x290, [0x48, 0x8B, 0xC8]);
            // mov rax,the multiplier of 100000; imul rcx,[the distances' multiplier].
            ReadOnlySpan<byte> scale = [0x48, 0xB8, 0x09, 0xE1, 0xD1, 0xC6, 0x11, 0x6B, 0xF1, 0x29, 0x48, 0x0F, 0xAF, 0x0D];
            if (!new ReadOnlySpan<byte>(at + 0x298, scale.Length).SequenceEqual(scale)) throw new InvalidOperationException("the lookup does not scale the distance at +298 as expected");
            _multiplier = (long*)(at + 0x2AA + *(int*)(at + 0x2A6));
            _state = (byte**)_game.GameState;
            _hook = Patches.Hook<LookupFn>((nint)at, Lookup);
        });
    }

    /// <summary>The function called at <paramref name="offset"/> of the lookup's code, when the call is preceded by <paramref name="before"/>.</summary>
    private static byte* Called(byte* at, int offset, byte[] before)
    {
        if (at[offset] != 0xE8 || !new ReadOnlySpan<byte>(at + offset - before.Length, before.Length).SequenceEqual(before))
            throw new InvalidOperationException($"the lookup does not call at +{offset:X} as expected");
        return at + offset + 5 + *(int*)(at + offset + 1);
    }

    /// <summary>Whether the lookup is hooked: the province's supply nodes (<see cref="SupplyProvCollect"/>) call it for a province without a value.</summary>
    internal bool Ready => _hook != null;

    internal long* Lookup(byte* system, long* result, int province, uint* tag, byte* map)
    {
        if (system == null || tag == null) return _hook!.OriginalFunction(system, result, province, tag, map);
        var thread = Memo.Thread;
        if (province >= 0 && thread != null && thread.TryLookup(map, (uint)province, out var place))
        {
            ref var value = ref thread.Value(place);
            if (value != Sentinel) { *result = value; return result; }
            value = Most;
            value = Least(system, province, Country(tag, _state, _game.TagToIndex), _state, _multiplier, _provinceDistance);
            *result = value;
            return result;
        }
        var hash = SupplySearch.Hash((uint)province);
        var entry = Probe(map, hash, province);
        if (entry == null)
        {
            long sentinel = Sentinel;
            var key = province;
            Emplaced emplaced = default;
            _emplace(map, (byte*)&emplaced, hash, &key, &sentinel);
            entry = emplaced.Bucket;
        }
        var held = *(long*)(entry + 0x10);
        if (held != Sentinel) { *result = held; return result; }
        *(long*)(entry + 0x10) = Most;
        var best = Least(system, province, Country(tag, _state, _game.TagToIndex), _state, _multiplier, _provinceDistance);
        *(long*)(entry + 0x10) = best;
        *result = best;
        return result;
    }

    /// <summary>
    /// The map's bucket for the key, or null when it is not in it: from the hash's place on while a bucket's probe
    /// length lets the key be further on, as the game's map looks.
    /// </summary>
    internal static byte* Probe(byte* map, uint hash, int key)
    {
        if (map == null) return null;
        var buckets = *(byte**)(map + 8);
        var mask = *(int*)(map + 0x14);
        if (buckets == null || mask < 0) return null;
        var bucket = buckets + (mask & (int)hash) * Bucket;
        byte probe = 1;
        while (bucket[4] >= probe)
        {
            if (*(int*)(bucket + 8) == key) return bucket;
            bucket += Bucket;
            probe++;
        }
        return null;
    }

    /// <summary>The country a tag names, as the game's lookup gives it: 0 for the tag 0, the tag table's entry else, the tag itself without a game state.</summary>
    internal static uint Country(uint* tag, byte** state, int tagToIndex)
    {
        if (*tag == 0) return 0;
        var game = *state;
        return game == null ? *tag : *(uint*)(*(byte**)(game + tagToIndex) + 4L * *(int*)tag);
    }

    /// <summary>
    /// The province's distance to the country's supply nodes: over the (node, country) pairs at +0x30 of the province's
    /// record, every node of the country that is not at the sentinel takes its own distance (+0x98) plus the province's
    /// distance to the node's province scaled by the multiplier; the least of them. A province without a record, or
    /// without pairs, has <see cref="Most"/>.
    /// </summary>
    private long Least(byte* system, int province, uint country) => Least(system, province, country, _state, _multiplier, _provinceDistance);

    internal static long Least(byte* system, int province, uint country, byte** state, long* multiplier, delegate* unmanaged<byte*, long*, int, long*> provinceDistance)
    {
        var index = *(int*)(*(byte**)(system + 0x40) + 4L * province);
        if (index < 0) return Most;
        var record = *(byte**)(system + 0x58) + (long)index * Record;
        if (record == null) return Most;
        var count = *(int*)(record + 0x3C);
        if (count <= 0) return Most;
        var nodes = *(byte**)(system + 0xB8);
        var scale = *multiplier;
        byte* provinceOf = null;
        var best = Most;
        var pairs = *(byte**)(record + 0x30);
        for (var pair = pairs; pair != pairs + count * 0x10; pair += 0x10)
        {
            if (*(ushort*)(pair + 2) != country) continue;
            var node = nodes + *(ushort*)pair * Node;
            var distance = *(long*)(node + 0x98);
            if (distance == Sentinel) continue;
            // The game asks the object at +8 of the game state for the province, the first call of its table.
            if (provinceOf == null) provinceOf = ((delegate* unmanaged<byte*, int, byte*>)(*(nint**)(*state + 8))[0])(*state + 8, province);
            long to;
            provinceDistance(provinceOf, &to, *(int*)(node + 4));
            // shortcut: the product is taken in 64 bits, the game's in 128; they differ only when a distance overflows.
            var total = unchecked(distance + SqrtMemo.Div(unchecked(to * scale), 14));
            if (total < best) best = total;
        }
        return best;
    }
}
