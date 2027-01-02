using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The game's stable sort of 16-byte items (two words, four bytes of padding and a quadword, ordered by the first
/// word, then the second, then the quadword) sorts a range of at most 32 items by insertion; its one caller hands
/// over nothing longer. Here the insertion sort is written out once more, and a longer range by a stable merge sort
/// on a buffer kept per thread.
/// </summary>
internal sealed unsafe class SortItem16
{
    [Function(CallingConventions.Microsoft)] internal delegate nint SortFn(nint first, nint last);

    private IHook<SortFn>? _sort;

    internal void Install(Logger log) =>
        Part.Try(log, "the sort of 16-byte items", () => _sort = Patches.Hook<SortFn>(Sig.Find(Signatures.SortItem16), OnSort));

    private nint OnSort(nint first, nint last)
    {
        Sort((Item*)first, last - first);
        return last;
    }

    internal struct Item
    {
        internal ushort A, B;
        internal uint Pad;
        internal long C;
    }

    [ThreadStatic] private static Item[]? t_buffer;

    /// <summary>Sorts <paramref name="count"/> items at <paramref name="first"/>, stably: by insertion up to 32, beyond by a merge sort.</summary>
    internal static void Sort(Item* first, long count)
    {
        if (count <= 1) return;
        if (count <= 32)
        {
            Insertion(first, first + count);
            return;
        }
        var buffer = t_buffer;
        if (buffer == null || buffer.Length < count)
        {
            var capacity = buffer == null ? 256 : buffer.Length;
            while (capacity < count) capacity <<= 1;
            t_buffer = buffer = new Item[capacity];
        }
        fixed (Item* spare = buffer) Merge(first, spare, count);
    }

    /// <summary>Whether <paramref name="x"/> comes before <paramref name="y"/>: by the first word, then the second, then the quadword.</summary>
    internal static bool Less(Item x, Item y)
    {
        var kx = ((uint)x.A << 16) | x.B;
        var ky = ((uint)y.A << 16) | y.B;
        return kx != ky ? kx < ky : x.C < y.C;
    }

    /// <summary>The game's insertion sort: an item below the first moves to the front, any other down to its place.</summary>
    private static void Insertion(Item* first, Item* last)
    {
        for (var current = first + 1; current < last; current++)
        {
            var value = *current;
            if (Less(value, *first))
            {
                var p = current;
                do { *p = *(p - 1); p--; } while (p > first);
                *first = value;
            }
            else
            {
                var hole = current;
                while (Less(value, *(hole - 1))) { *hole = *(hole - 1); hole--; }
                *hole = value;
            }
        }
    }

    /// <summary>A stable merge sort: runs of 16 insertion sorted, then merged pairwise between the array and the buffer until whole.</summary>
    private static void Merge(Item* first, Item* spare, long count)
    {
        const int Run = 16;
        for (var i = 0; i < count; i += Run) Insertion(first + i, first + Math.Min(i + Run, count));
        var source = first;
        var destination = spare;
        for (long width = Run; width < count; width <<= 1)
        {
            for (long low = 0; low < count; low += width << 1)
            {
                var middle = Math.Min(low + width, count);
                var high = Math.Min(low + (width << 1), count);
                long i = low, j = middle, k = low;
                while (i < middle && j < high) destination[k++] = Less(source[j], source[i]) ? source[j++] : source[i++];
                while (i < middle) destination[k++] = source[i++];
                while (j < high) destination[k++] = source[j++];
            }
            var back = source;
            source = destination;
            destination = back;
        }
        if (source != first)
            for (var i = 0; i < count; i++) first[i] = source[i];
    }
}
