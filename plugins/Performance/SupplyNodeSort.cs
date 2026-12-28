using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The supply update's worker share that sorts each node's two lists: the records of 24 bytes (at +0x18, their
/// count at +0x24) by the country the tag table gives their tags (at +0x10), then two unsigned ints (at 0 and 4),
/// and the entries of 16 bytes (at +0x30, their count at +0x3C) by two unsigned shorts (the one at 0 over the one
/// at 2) and a signed int64 (at +8); both stable, as the game's sorts. The game asks the tag table through its own
/// function for every comparison; here each record's country is read once.
/// </summary>
internal sealed unsafe class SupplyNodeSort
{
    [Function(CallingConventions.Microsoft)] internal delegate void BodyFn(nint context, nint range);

    private const int Run = 16;
    private static JitLayout _game = null!;
    // The thread's buffers for the merges (a copy of the records, the records' countries and a copy of them, a copy of the entries), kept for the next sort.
    [ThreadStatic] private static byte* _records, _entries;
    [ThreadStatic] private static uint* _countries, _countriesCopy;
    [ThreadStatic] private static int _room;
    private IHook<BodyFn>? _hook;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the supply nodes' sort", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the supply nodes' sort", () => _hook = Patches.Hook<BodyFn>(Sig.Find(Signatures.SupplyNodeSort), Sort));
    }

    private void Sort(nint context, nint range)
    {
        var cur = *(int*)range;
        var end = *(int*)(range + 4);
        if (cur == end) return;
        var game = *(byte**)_game.GameState;
        if (game == null || *(byte**)(game + _game.TagToIndex) == null) { _hook!.OriginalFunction(context, range); return; }
        var table = *(uint**)(game + _game.TagToIndex);
        var nodes = *(byte**)(*(byte**)(*(byte**)context) + 0x138);
        for (; cur != end; cur++)
        {
            var node = nodes + (long)cur * 0xD8;
            var count = *(int*)(node + 0x24);
            if (count > 1) Sort24(*(byte**)(node + 0x18), count, table);
            count = *(int*)(node + 0x3C);
            if (count > 1) Sort16(*(byte**)(node + 0x30), count);
        }
    }

    /// <summary>Whether the record at <paramref name="a"/> (of the country <paramref name="countryA"/>) comes before the one at <paramref name="b"/>: the countries first, then the unsigned ints at 0 and 4.</summary>
    private static bool Less24(byte* a, uint countryA, byte* b, uint countryB) =>
        countryA != countryB ? countryA < countryB : *(uint*)a != *(uint*)b ? *(uint*)a < *(uint*)b : *(uint*)(a + 4) < *(uint*)(b + 4);

    /// <summary>Whether the entry at <paramref name="a"/> comes before the one at <paramref name="b"/>: its two shorts at 0 and 2 as one key, then the int64 at +8.</summary>
    internal static bool Less16(byte* a, byte* b)
    {
        var keyA = (uint)(*(ushort*)a << 16) | *(ushort*)(a + 2);
        var keyB = (uint)(*(ushort*)b << 16) | *(ushort*)(b + 2);
        return keyA != keyB ? keyA < keyB : *(long*)(a + 8) < *(long*)(b + 8);
    }

    /// <summary>
    /// The records (24 bytes each) in their order, stably. Up to 32 are inserted in place; more are insertion-sorted
    /// in runs of 16 and merged from the thread's buffers, with each record's country read once into a list of its
    /// own that moves with the records. Records already in their order are left as they are.
    /// </summary>
    internal static void Sort24(byte* records, int count, uint* table)
    {
        if (count <= 32)
        {
            Span<uint> room = stackalloc uint[32];
            var local = (uint*)Unsafe.AsPointer(ref room[0]);
            Fill(records, count, table, local);
            if (Sorted24(records, count, local)) return;
            Insert24(records, count, 0, local);
            return;
        }
        MakeRoom(count);
        var countries = _countries;
        Fill(records, count, table, countries);
        if (Sorted24(records, count, countries)) return;
        for (var start = 0; start < count; start += Run) Insert24(records, Math.Min(start + Run, count), start, countries);
        var from = records;
        var to = _records;
        var fromCountries = countries;
        var toCountries = _countriesCopy;
        for (var width = Run; width < count; width <<= 1)
        {
            for (var low = 0; low < count; low += width << 1)
            {
                var middle = Math.Min(low + width, count);
                var high = Math.Min(low + (width << 1), count);
                var left = low;
                var right = middle;
                var at = low;
                if (middle < high && !Less24(from + middle * 24L, fromCountries[middle], from + (middle - 1L) * 24, fromCountries[middle - 1]))
                {
                    Move(from, to, low, low, high - low);
                    new Span<uint>(fromCountries + low, high - low).CopyTo(new Span<uint>(toCountries + low, high - low));
                    continue;
                }
                while (left < middle && right < high)
                {
                    if (Less24(from + right * 24L, fromCountries[right], from + left * 24L, fromCountries[left])) { Copy24(to + at * 24L, from + right * 24L); toCountries[at] = fromCountries[right++]; }
                    else { Copy24(to + at * 24L, from + left * 24L); toCountries[at] = fromCountries[left++]; }
                    at++;
                }
                if (left < middle) { Move(from, to, left, at, middle - left); CopyCountries(fromCountries, toCountries, left, at, middle - left); }
                else if (right < high) { Move(from, to, right, at, high - right); CopyCountries(fromCountries, toCountries, right, at, high - right); }
            }
            var swap = from; from = to; to = swap;
            var swapCountries = fromCountries; fromCountries = toCountries; toCountries = swapCountries;
        }
        if (@from != records) Move(@from, records, 0, 0, count);
    }

    private static void Move(byte* from, byte* to, int start, int at, int count) => Buffer.MemoryCopy(from + start * 24L, to + at * 24L, (nuint)count * 24, (nuint)count * 24);
    private static void CopyCountries(uint* from, uint* to, int start, int at, int count) => new Span<uint>(from + start, count).CopyTo(new Span<uint>(to + at, count));

    private static void Copy24(byte* to, byte* from)
    {
        *(ulong*)to = *(ulong*)from;
        *(ulong*)(to + 8) = *(ulong*)(from + 8);
        *(ulong*)(to + 16) = *(ulong*)(from + 16);
    }

    /// <summary>Each record's country: the tag table's entry for its tag (at +0x10), the country 0 for the tag 0.</summary>
    private static void Fill(byte* records, int count, uint* table, uint* countries)
    {
        for (var i = 0; i < count; i++)
        {
            var tag = *(uint*)(records + i * 24L + 0x10);
            countries[i] = tag != 0 ? table[tag] : 0;
        }
    }

    /// <summary>Whether the records are in their order already.</summary>
    private static bool Sorted24(byte* records, int count, uint* countries)
    {
        for (var i = 1; i < count; i++)
            if (Less24(records + i * 24L, countries[i], records + (i - 1L) * 24, countries[i - 1])) return false;
        return true;
    }

    /// <summary>An insertion sort of the records from <paramref name="start"/> to <paramref name="stop"/> (exclusive), their countries moving with them.</summary>
    private static void Insert24(byte* records, int stop, int start, uint* countries)
    {
        var record = stackalloc byte[24];
        for (var i = start + 1; i < stop; i++)
        {
            Copy24(record, records + i * 24L);
            var country = countries[i];
            var j = i;
            while (j > start && Less24(record, country, records + (j - 1L) * 24, countries[j - 1]))
            {
                Copy24(records + j * 24L, records + (j - 1L) * 24);
                countries[j] = countries[j - 1];
                j--;
            }
            Copy24(records + j * 24L, record);
            countries[j] = country;
        }
    }

    /// <summary>
    /// The entries (16 bytes each) in their order, stably: inserted in place up to 32, else insertion-sorted in
    /// runs of 16 and merged from the thread's buffer. Entries already in their order are left as they are.
    /// </summary>
    internal static void Sort16(byte* entries, int count)
    {
        if (Sorted16(entries, count)) return;
        if (count <= 32) { Insert16(entries, count, 0); return; }
        MakeRoom(count);
        for (var start = 0; start < count; start += Run) Insert16(entries, Math.Min(start + Run, count), start);
        var from = entries;
        var to = _entries;
        for (var width = Run; width < count; width <<= 1)
        {
            for (var low = 0; low < count; low += width << 1)
            {
                var middle = Math.Min(low + width, count);
                var high = Math.Min(low + (width << 1), count);
                var left = low;
                var right = middle;
                var at = low;
                if (middle < high && !Less16(from + middle * 16L, from + (middle - 1L) * 16))
                {
                    Buffer.MemoryCopy(from + low * 16L, to + low * 16L, (nuint)(high - low) * 16, (nuint)(high - low) * 16);
                    continue;
                }
                while (left < middle && right < high)
                {
                    if (Less16(from + right * 16L, from + left * 16L)) Copy16(to + at++ * 16L, from + right++ * 16L);
                    else Copy16(to + at++ * 16L, from + left++ * 16L);
                }
                if (left < middle) Buffer.MemoryCopy(from + left * 16L, to + at * 16L, (nuint)(middle - left) * 16, (nuint)(middle - left) * 16);
                else if (right < high) Buffer.MemoryCopy(from + right * 16L, to + at * 16L, (nuint)(high - right) * 16, (nuint)(high - right) * 16);
            }
            var swap = from; from = to; to = swap;
        }
        if (@from != entries) Buffer.MemoryCopy(@from, entries, (nuint)count * 16, (nuint)count * 16);
    }

    private static void Copy16(byte* to, byte* from)
    {
        *(ulong*)to = *(ulong*)from;
        *(ulong*)(to + 8) = *(ulong*)(from + 8);
    }

    private static bool Sorted16(byte* entries, int count)
    {
        for (var i = 1; i < count; i++)
            if (Less16(entries + i * 16L, entries + (i - 1L) * 16)) return false;
        return true;
    }

    private static void Insert16(byte* entries, int stop, int start)
    {
        var entry = stackalloc byte[16];
        for (var i = start + 1; i < stop; i++)
        {
            Copy16(entry, entries + i * 16L);
            var j = i;
            while (j > start && Less16(entry, entries + (j - 1L) * 16))
            {
                Copy16(entries + j * 16L, entries + (j - 1L) * 16);
                j--;
            }
            Copy16(entries + j * 16L, entry);
        }
    }

    /// <summary>Makes the thread's buffers hold <paramref name="count"/> items, doubling them when they do not.</summary>
    private static void MakeRoom(int count)
    {
        if (_room >= count) return;
        var room = Math.Max(count, _room * 2);
        _records = (byte*)NativeMemory.Realloc(_records, (nuint)room * 24);
        _entries = (byte*)NativeMemory.Realloc(_entries, (nuint)room * 16);
        _countries = (uint*)NativeMemory.Realloc(_countries, (nuint)room * sizeof(uint));
        _countriesCopy = (uint*)NativeMemory.Realloc(_countriesCopy, (nuint)room * sizeof(uint));
        _room = room;
    }
}
