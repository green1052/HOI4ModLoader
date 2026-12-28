using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Three of the game's lookups of an object by its id (the word at +8 of each object) in an array (the data at +0,
/// the size at +0xC) walk the array from its second place and give the first object when the id is not there. Here
/// the place found the time before is remembered on the thread (128 places, told apart by the array, its size, its
/// first and last object, and the id) and used again while the object there still has the id; otherwise the array
/// is walked as the game does, with a hint to the processor four objects ahead.
/// </summary>
internal sealed unsafe class ObjectById
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint array, int id);

    private const int Size = 0x0C, Slots = 128, Id = 8;

    private struct Entry(byte** data, byte* first, byte* last, int size, int key, int idx)
    {
        internal byte** Data = data;
        internal byte* P0 = first, Last = last;
        internal int Size = size, Key = key, Idx = idx;
    }

    [ThreadStatic] private static Entry[]? _slots;

    internal void Install(Logger log)
    {
        Part.Try(log, "the lookups of an object by its id", () =>
        {
            var sites = Sig.FindAll(Signatures.ObjectById, 3);
            foreach (var site in sites) Patches.Hook<FindFn>(site, Find);
        });
    }

    /// <summary>Forgets what the thread remembered.</summary>
    internal static void Reset() => _slots = null;

    private static nint Find(nint array, int id)
    {
        var size = *(int*)(array + Size);
        return (nint)Find(*(byte***)array, size, id);
    }

    /// <summary>
    /// The object with the id (its word at +8) from the second place on, the place found before used again while the
    /// object there still has the id; the first object when the id is not there, and null for no array or no size.
    /// </summary>
    internal static byte* Find(byte** data, int size, int id)
    {
        if (data == null || size <= 0) return null;
        var first = data[0];
        if (size <= 1) return first;
        var last = data[size - 1];
        var slots = _slots ??= new Entry[Slots];
        var place = (unchecked((uint)id * 2654435761u) ^ (uint)((ulong)data >> 6)) & (Slots - 1);
        var entry = slots[place];
        if (entry.Data == data && entry.Size == size && entry.Key == id && entry.P0 == first && entry.Last == last && entry.Idx > 0 && entry.Idx < size)
        {
            var candidate = data[entry.Idx];
            if (candidate != null && *(int*)(candidate + Id) == id) return candidate;
        }

        var i = 1;
        for (; i + 4 < size; i++)
        {
            Sse.Prefetch0(data[i + 4]);
            if (Holds(i)) return data[i];
        }
        for (; i < size; i++)
            if (Holds(i)) return data[i];
        return first;

        bool Holds(int at)
        {
            var obj = data[at];
            if (obj == null || *(int*)(obj + Id) != id) return false;
            slots[place] = new Entry(data, first, last, size, id, at);
            return true;
        }
    }
}
