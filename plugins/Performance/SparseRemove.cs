using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A sparse set of tagged objects (a country's list of things that point back at it) is removed from every
/// container holding it: the game looks the set's index up in the container's index map, then walks the whole
/// array to swap every occurrence out. Here the entry at the index is taken out in one step when it is the set
/// itself, and only otherwise is the array walked as the game does. A tag's index is read from the game state's
/// tag table, as the game's own tag lookup does.
/// </summary>
internal sealed unsafe class SparseRemove
{
    [Function(CallingConventions.Microsoft)] internal delegate void RemoveFn(nint self);

    private const int Containers = 0x20, Count = 0x2C, Reset = 0x14;
    private const int Array = 0xC8, Size = 0xD4, IndexMap = 0xE0, IndexCap = 0xEC;
    private static JitLayout _game = null!;
    private IHook<RemoveFn>? _remove;

    /// <summary>A tag's index, as the game's own lookup reads it: the game state's tag table's entry for the tag.</summary>
    internal static Func<uint, int> IndexOf { get; set; } = _ => throw new InvalidOperationException("the tag table is not known yet");

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the sparse set", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the sparse set's remove all", () =>
        {
            IndexOf = TagIndex;
            _remove = Patches.Hook<RemoveFn>(Sig.Find(Signatures.SparseRemoveAll), Remove);
        });
    }

    private static int TagIndex(uint tag)
    {
        var state = *(nint*)_game.GameState;
        if (state == 0) return (int)tag;
        return *(int*)(*(nint*)(state + _game.TagToIndex) + 4L * (int)tag);
    }

    private static void Remove(nint self)
    {
        if (self == 0) return;
        var count = *(int*)(self + Count);
        if (count > 0)
        {
            var containers = *(nint*)(self + Containers);
            if (containers == 0) return;
            var raw = *(uint*)self;
            var id = raw == 0 ? 0 : IndexOf(raw);
            if (id < 0) return;
            for (var i = 0; i < count; i++)
            {
                var container = *(byte**)(containers + 8L * i);
                if (container == null) continue;
                TakeOut(container, (byte*)self, id);
            }
        }
        *(int*)(self + Count) = 0;
        *(int*)(self + Reset) = 0;
    }

    /// <summary>
    /// Takes <paramref name="self"/> out of one container's array through its index map: in one step when the
    /// entry at the set's index is the set itself, otherwise by walking the array as the game does. The container's
    /// array is at +0xC8, its size at +0xD4, its index map at +0xE0 and the map's capacity at +0xEC.
    /// </summary>
    internal static void TakeOut(byte* container, byte* self, int id)
    {
        var cap = *(int*)(container + IndexCap);
        if (cap <= id) return;
        var map = *(int**)(container + IndexMap);
        if (map == null) return;
        var pos = map[id];
        if (pos == -1) return;
        map[id] = -1;
        var entries = *(byte***)(container + Array);
        var size = *(int*)(container + Size);
        if (entries == null || size <= 0) return;

        if ((uint)pos < (uint)size && entries[pos] == self)
        {
            size--;
            entries[pos] = entries[size];
            *(int*)(container + Size) = size;
            if (pos < size && entries[pos] != null) FixIndex(entries[pos], pos, map, cap);
        }
        else
        {
            var end = Walk(entries, self, size, map, cap);
            if (size - end > 0) *(int*)(container + Size) = end;
        }
    }

    private static void FixIndex(byte* moved, int pos, int* map, int cap)
    {
        var raw = *(uint*)moved;
        var movedId = raw == 0 ? 0 : IndexOf(raw);
        if ((uint)movedId < (uint)cap) map[movedId] = pos;
    }

    /// <summary>
    /// The game's own walk of the array: every occurrence of <paramref name="self"/> gets the last entry in its
    /// place, that entry's index made known when it moved; gives the array's new size.
    /// </summary>
    internal static int Walk(byte** entries, byte* self, int size, int* map, int cap)
    {
        var cur = 0;
        var end = size;
        while (cur != end)
        {
            if (entries[cur] == self)
            {
                end--;
                if (cur != end)
                {
                    var moved = entries[end];
                    entries[cur] = moved;
                    if (moved != null && moved != self) FixIndex(moved, cur, map, cap);
                }
            }
            else cur++;
        }
        return end;
    }
}
