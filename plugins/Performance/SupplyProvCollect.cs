using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
// The supply memo's lookup, and the allocator's table: the allocation at +8 and the free at +0x10.
using unsafe LookupFn = delegate* unmanaged<byte*, long*, int, uint*, byte*, long*>;
using unsafe AllocateFn = delegate* unmanaged<byte*, nuint, nuint, byte*>;
using unsafe FreeFn = delegate* unmanaged<byte*, byte*, void>;

namespace Performance;

/// <summary>
/// The collection of a province's supply nodes over the province's countries (the tag list at +0xE8): every (node,
/// country) entry of a country's supply object whose node is not disabled (the byte at +0x1E) gives a 24-byte record
/// in the list at +0x218, the entry and the node's distance. The game asks its memo lookup for every node; here
/// the thread's memo and the map's own buckets are read first, and only a province without a value is left to the
/// lookup. A full list grows through its allocator, as the game's does.
/// </summary>
internal sealed unsafe class SupplyProvCollect
{
    [Function(CallingConventions.Microsoft)] internal delegate void CollectFn(byte* self, byte* province, byte** system, byte* map);

    private const int Country = 0x320;
    private static JitLayout _game = null!;
    private static SupplyMemo _memo = null!;
    private IHook<CollectFn>? _hook;

    internal void Install(Logger log, SupplyMemo memo)
    {
        Part.Try(log, "the game's layout for the province's supply nodes", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the province's supply nodes", () =>
        {
            if (!memo.Ready) throw new InvalidOperationException("the supply memo's lookup is off");
            // The pattern lies in the body, the piece the head falls into once it has read the country tags: the head is the function that ends where the body begins.
            var (body, _) = Sig.Function(Sig.Find(Signatures.SupplyProvCollect));
            var (head, till) = Sig.Function(body - 1);
            if (body == 0 || till != body) throw new InvalidOperationException("the collection's head does not end where its body begins");
            _memo = memo;
            _hook = Patches.Hook<CollectFn>(head, (self, province, system, map) => Collect(self, province, system, map, &Lookup, *(uint**)(*(nint*)_game.GameState + _game.TagToIndex)));
        });
    }

    /// <summary>The memo's own lookup, as the game's function is hooked to.</summary>
    [UnmanagedCallersOnly]
    private static long* Lookup(byte* system, long* result, int province, uint* tag, byte* map) => _memo.Lookup(system, result, province, tag, map);

    /// <summary>
    /// The collection: over the tags, the country's supply object (0x320 bytes each, the entries at +0x1B8 and their
    /// count at +0x1C4), every entry with a node not disabled. A node's distance is the thread memo's value, else
    /// the map's bucket's, else what the lookup gives for the province (the int at +0x18) and the province's own
    /// tag (the int at +8 of the object at +0x78); the greatest distance leaves the entry out.
    /// </summary>
    internal static void Collect(byte* self, byte* province, byte** system, byte* map, LookupFn lookup, uint* table)
    {
        var tag = *(uint**)(self + 0xE8);
        var end = tag + *(int*)(self + 0xF4);
        if (tag == end) return;
        var local = *(int*)(*(byte**)(province + 0x78) + 8);
        var countries = *system;
        var thread = SupplyMemo.Memo.Thread;
        for (; tag != end; tag++)
        {
            var supply = countries + (long)(*tag != 0 ? table[*tag] : 0) * Country;
            var entry = *(byte**)(supply + 0x1B8);
            var last = entry + (long)*(int*)(supply + 0x1C4) * 0x10;
            for (; entry != last; entry += 0x10)
            {
                var node = *(byte**)(entry + 8);
                if (node[0x1E] != 0) continue;
                var id = *(int*)(node + 0x18);
                long distance;
                if (id < 0 || thread == null || !thread.TryProbe(map, (uint)id, out distance))
                {
                    distance = SupplyMemo.Sentinel;
                    var bucket = SupplyMemo.Probe(map, SupplySearch.Hash((uint)id), id);
                    if (bucket != null) distance = *(long*)(bucket + 0x10);
                }
                if (distance == SupplyMemo.Sentinel) distance = *lookup(self, &distance, id, (uint*)&local, map);
                if (distance == SupplyMemo.Most) continue;
                Push(self, entry, distance);
            }
        }
    }

    /// <summary>
    /// A record at the end of the list (the array at +0x218, the capacity at +0x220, the size at +0x224, the
    /// allocator at +0x228): a full list is grown to 1.5 times its capacity by the allocator's table (the
    /// allocation at +8, the free at +0x10), the old records moved over and the old array given back.
    /// </summary>
    internal static void Push(byte* self, byte* entry, long distance)
    {
        var capacity = *(int*)(self + 0x220);
        var size = *(int*)(self + 0x224);
        if (size != capacity)
        {
            Write(*(byte**)(self + 0x218) + size * 24L, entry, distance);
            *(int*)(self + 0x224) = size + 1;
            return;
        }
        var grown = Math.Max((int)(capacity * 1.5f), size + 1);
        var allocator = *(byte**)(self + 0x228);
        var table = *(nint**)allocator;
        var buffer = ((AllocateFn)table[1])(allocator, (nuint)grown * 24, 8);
        Write(buffer + size * 24L, entry, distance);
        var old = *(byte**)(self + 0x218);
        if (size > 0) Buffer.MemoryCopy(old, buffer, (nuint)size * 24, (nuint)size * 24);
        *(int*)(self + 0x224) = 0;
        ((FreeFn)table[2])(allocator, old);
        *(byte**)(self + 0x218) = buffer;
        *(int*)(self + 0x220) = grown;
        *(int*)(self + 0x224) = size + 1;
    }

    private static void Write(byte* to, byte* entry, long distance)
    {
        *(ulong*)to = *(ulong*)entry;
        *(ulong*)(to + 8) = *(ulong*)(entry + 8);
        *(long*)(to + 16) = distance;
    }
}
