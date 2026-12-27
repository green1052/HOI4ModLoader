using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The game's flags (a country's, a state's, the world's) are one array of 48-byte entries, and asking for a flag
/// walks it from the start. A container with 16 or more flags is indexed on the thread that asks, and the index is
/// used again while nothing was added to or removed from any container. Smaller ones, and any with more than 16384
/// flags, are walked as the game does.
/// </summary>
internal sealed unsafe class FlagIndex
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint container, uint flag);
    [Function(CallingConventions.Microsoft)] internal delegate nint AddFn(nint container, uint flag);
    [Function(CallingConventions.Microsoft)] internal delegate nint RemFn(nint array, int index);

    private const int Entries = 0x08, Count = 0x14;
    internal const int EntrySize = 0x30, EntryId = 0x08, Least = 16, Most = 16384, Slots = 16;
    private const ulong Golden = 0x9E3779B97F4A7C15, Mix = 0xBF58476D1CE4E5B9;

    /// <summary>What was added to or removed from a container since: an index of the time before is not used again.</summary>
    private static int _changed;
    [ThreadStatic] private static Index? _thread;

    private IHook<FindFn>? _find;
    private IHook<AddFn>? _add;
    private IHook<RemFn>? _rem;

    /// <summary>Installs the index, after the two that change a container: without both of them it stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the flags' additions and removals", () =>
        {
            _add = Patches.Hook<AddFn>(Sig.Find(Signatures.FlagAdd), Added);
            _rem = Patches.Hook<RemFn>(Sig.Find(Signatures.FlagRem), Removed);
        });
        if (_add == null || _rem == null) return;
        Part.Try(log, "the flags' index", () => _find = Patches.Hook<FindFn>(Sig.Find(Signatures.FlagFind), Find));
    }

    private nint Find(nint container, uint flag)
    {
        if (container == 0) return 0;
        var count = *(int*)(container + Count);
        if (count <= 0) return 0;
        var entries = *(nint*)(container + Entries);
        if (entries == 0 || count < Least || count > Most) return Linear(entries, count, flag);
        var changed = Volatile.Read(ref _changed);
        var index = _thread ??= new Index();
        foreach (var slot in index.Slots)
            if (slot.Container == container && slot.Entries == entries && slot.Count == count && slot.Changed == changed)
                return slot.Table.Probe(entries, count, flag);
        // None holds this container: the next place in turn is made over for it.
        var over = index.Slots[index.Next++ & (Slots - 1)];
        try { over.Table.Build(entries, count); }
        catch (Exception) { over.Container = 0; return Linear(entries, count, flag); }
        over.Container = container;
        over.Entries = entries;
        over.Count = count;
        over.Changed = changed;
        return over.Table.Probe(entries, count, flag);
    }

    private nint Added(nint container, uint flag)
    {
        var (entries, count) = container != 0 ? (*(nint*)(container + Entries), *(int*)(container + Count)) : (0, 0);
        var result = _add!.OriginalFunction(container, flag);
        if (container != 0 && (*(nint*)(container + Entries) != entries || *(int*)(container + Count) != count)) Interlocked.Increment(ref _changed);
        return result;
    }

    private nint Removed(nint array, int index)
    {
        var result = _rem!.OriginalFunction(array, index);
        Interlocked.Increment(ref _changed);
        return result;
    }

    /// <summary>The indexes of one thread: a place for each of the containers it asks about most recently.</summary>
    private sealed class Index
    {
        internal readonly Place[] Slots = [.. Enumerable.Range(0, FlagIndex.Slots).Select(_ => new Place())];
        internal uint Next;
    }

    private sealed class Place
    {
        internal readonly Table Table = new();
        internal nint Container, Entries;
        internal int Count, Changed;
    }

    private static ulong Mix64(uint id)
    {
        var x = id * Golden;
        x ^= x >> 30;
        x *= Mix;
        return x ^ (x >> 27);
    }

    /// <summary>
    /// One container's index: a place for each of its entries (the first one with its id) in a table of ids twice
    /// as many places as entries, 64 at the least, and a 256-bit filter over the ids. A lookup the filter fails is
    /// nothing; one the table does not settle is the game's own walk.
    /// </summary>
    internal sealed class Table
    {
        private uint[] _ids = new uint[64];
        private int[] _places = new int[64];
        private readonly ulong[] _filter = new ulong[4];
        private uint _mask;

        /// <summary>The capacity of the table: the least power of two that is at least twice the count plus one, 64 at the least.</summary>
        internal static int Capacity(int count)
        {
            var capacity = 64;
            for (var least = count * 2 + 1; capacity < least; capacity <<= 1) { }
            return capacity;
        }

        /// <summary>Indexes the <paramref name="count"/> entries at <paramref name="entries"/>: the first entry of an id, each in the first free place from its hash on.</summary>
        internal void Build(nint entries, int count)
        {
            var capacity = Capacity(count);
            if (_ids.Length != capacity)
            {
                _ids = new uint[capacity];
                _places = new int[capacity];
            }
            Array.Fill(_places, -1);
            Array.Clear(_filter);
            _mask = (uint)capacity - 1;
            for (var i = 0; i < count; i++)
            {
                var id = *(uint*)(entries + i * EntrySize + EntryId);
                var hash = Mix64(id);
                _filter[(hash & 255) >> 6] |= 1UL << (int)(hash & 63);
                _filter[(hash >> 8 & 255) >> 6] |= 1UL << (int)(hash >> 8 & 63);
                uint place = (uint)hash & _mask;
                while (_places[place] >= 0 && _ids[place] != id) place = (place + 1) & _mask;
                if (_places[place] < 0)
                {
                    _ids[place] = id;
                    _places[place] = i;
                }
            }
        }

        /// <summary>The entry with the id, or 0: through the filter and the table, by the game's walk when the table does not settle it.</summary>
        internal nint Probe(nint entries, int count, uint id)
        {
            if (entries == 0 || count <= 0) return 0;
            if (_ids.Length == 0 || _mask + 1 > (uint)_ids.Length) return Linear(entries, count, id);
            var hash = Mix64(id);
            if ((_filter[(hash & 255) >> 6] & 1UL << (int)(hash & 63)) == 0 || (_filter[(hash >> 8 & 255) >> 6] & 1UL << (int)(hash >> 8 & 63)) == 0) return 0;
            uint place = (uint)hash & _mask;
            for (var step = 0u; step <= _mask; step++)
            {
                var index = _places[place];
                if (index < 0) return 0;
                if (_ids[place] == id)
                {
                    if (index < count)
                    {
                        var entry = entries + index * EntrySize;
                        if (*(uint*)(entry + EntryId) == id) return entry;
                    }
                    break;
                }
                place = (place + 1) & _mask;
            }
            return Linear(entries, count, id);
        }
    }

    /// <summary>The game's own walk: the first entry with the id, or 0.</summary>
    internal static nint Linear(nint entries, int count, uint id)
    {
        if (entries == 0 || count <= 0) return 0;
        for (var i = 0; i < count; i++)
            if (*(uint*)(entries + i * EntrySize + EntryId) == id) return entries + i * EntrySize;
        return 0;
    }
}
