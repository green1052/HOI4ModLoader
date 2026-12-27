using System.Numerics;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The sort of the map's render keys (SortRenderKeys): an LSD radix sort by key, then by value within equal keys. A
/// long list is sorted in four parts at once on the sort's own threads and merged by its caller.
/// </summary>
internal static unsafe partial class MapRender
{
    [Function(CallingConventions.Microsoft)] internal delegate void SortFn(nint first, nint last, nint ideal, byte pred);

    /// <summary>A render key: what it sorts by, a pad, and what it stands for.</summary>
    [StructLayout(LayoutKind.Sequential)] internal struct KeyVal16 { internal int Key; internal uint Pad; internal ulong Val; }

    /// <summary>The sort's job: the keys and where its four parts begin.</summary>
    internal readonly struct Job(KeyVal16* items, nuint* bounds)
    {
        internal readonly KeyVal16* Items = items;
        internal readonly nuint* Bounds = bounds;
    }

    private const int ParallelFrom = 4096, Chunks = 4, Small = 32, RadixFrom = 192;

    private static SortThreads<Job>? _threads;
    [ThreadStatic] private static KeyVal16[]? _scratch; // each thread's second buffer for a sort

    // The game calls this on the thread that builds its draw list: it allocates only when a buffer has to grow.
    internal static void Sort(nint first, nint last, nint ideal, byte pred)
    {
        if (first == 0 || last <= first + sizeof(KeyVal16)) return;
        var items = (KeyVal16*)first;
        var count = (nuint)(last - first) / (nuint)sizeof(KeyVal16);
        if (count < ParallelFrom)
        {
            RadixSort(items, count);
            return;
        }

        // Four parts sorted at once on the sort's own threads, the calling one among them, then merged here in a fixed
        // order: whatever thread finishes when, the result is the same.
        var bounds = stackalloc nuint[Chunks + 1];
        for (var c = 0; c <= Chunks; c++) bounds[c] = count * (nuint)c / Chunks;
        _threads ??= new SortThreads<Job>(PoolThreads(Cpu.Info));
        fixed (KeyVal16* scratch = Scratch(count))
        {
            _threads.Run(new Job(items, bounds), static (job, c) => RadixSort(job.Items + job.Bounds[c], job.Bounds[c + 1] - job.Bounds[c]));
            Merge(items + bounds[0], items + bounds[1], items + bounds[1], items + bounds[2], scratch + bounds[0]);
            Merge(items + bounds[2], items + bounds[3], items + bounds[3], items + bounds[4], scratch + bounds[2]);
            Merge(scratch + bounds[0], scratch + bounds[2], scratch + bounds[2], scratch + bounds[4], items);
        }
    }

    /// <summary>
    /// How many threads of its own the sort gets: the CPU model's recommended worker count less the calling thread's,
    /// so two to six threads in all, three at most on a Steam Deck. Fast cores only where the CPU's cores differ, else
    /// every CPU the process may run on, at most 12.
    /// </summary>
    internal static int PoolThreads(Cpu.Layout cpu)
    {
        int active;
        if (cpu.Asymmetric && cpu.FastCpuSets > 0)
        {
            active = cpu.FastCpuSets;
            if (!cpu.FastCoresSpanGroups && cpu.FastMask != 0) active = Math.Min(active, BitOperations.PopCount(cpu.FastMask));
        }
        else
        {
            active = cpu.LogicalCpus > 0 ? cpu.LogicalCpus : 1;
            if (active <= 64 && Kernel.GetProcessAffinityMask(-1, out var process, out _) && process != 0) active = Math.Min(active, BitOperations.PopCount(process));
        }
        var workers = Math.Clamp(active, 1, 12) - 1;
        if (cpu.SteamDeck && workers > 3) workers = 3;
        return Math.Clamp(workers, 2, 6) - 1;
    }

    /// <summary>This thread's second buffer for a sort, grown to <paramref name="count"/> keys when needed.</summary>
    private static KeyVal16[] Scratch(nuint count) => _scratch is { Length: var have } && have >= (long)count ? _scratch : _scratch = new KeyVal16[(int)count];

    /// <summary>
    /// Sorts <paramref name="count"/> keys by key, then by value: below 192 keys one insertion sort; else the keys in
    /// four radix passes of 8 bits, a pass every key shares skipped, then the values sorted within each run of equal
    /// keys. The order is what a stable sort by (key, value) gives.
    /// </summary>
    internal static void RadixSort(KeyVal16* items, nuint count)
    {
        if (count <= 1) return;
        if (count < RadixFrom)
        {
            InsertionSort(items, count, byValue: false);
            return;
        }

        Span<uint> histogram = stackalloc uint[4 * 256];
        histogram.Clear();
        for (nuint k = 0; k < count; k++)
        {
            var key = (uint)items[k].Key ^ 0x80000000u; // a signed key in unsigned order
            histogram[(int)(key & 0xFF)]++;
            histogram[256 + (int)((key >> 8) & 0xFF)]++;
            histogram[512 + (int)((key >> 16) & 0xFF)]++;
            histogram[768 + (int)(key >> 24)]++;
        }

        fixed (KeyVal16* scratch = Scratch(count))
        {
            var from = items;
            var to = scratch;
            for (var pass = 0; pass < 4; pass++)
            {
                var counts = histogram.Slice(pass * 256, 256);
                var shared = false;
                for (var b = 0; b < 256; b++)
                    if (counts[b] == count) { shared = true; break; }
                if (shared) continue;

                uint sum = 0;
                for (var b = 0; b < 256; b++)
                {
                    var c = counts[b];
                    counts[b] = sum;
                    sum += c;
                }
                var shift = pass * 8;
                for (nuint k = 0; k < count; k++)
                {
                    var bucket = (((uint)from[k].Key ^ 0x80000000u) >> shift) & 0xFF;
                    to[counts[(int)bucket]++] = from[k];
                }
                var swap = from; from = to; to = swap;
            }
            if (from != items) Buffer.MemoryCopy(from, items, count * (nuint)sizeof(KeyVal16), count * (nuint)sizeof(KeyVal16));
        }

        for (nuint start = 0; start < count;)
        {
            var key = items[start].Key;
            var end = start + 1;
            while (end < count && items[end].Key == key) end++;
            var run = end - start;
            if (run > 1)
            {
                if (run <= Small) InsertionSort(items + start, run, byValue: true);
                else new Span<KeyVal16>(items + start, (int)run).Sort((x, y) => x.Val.CompareTo(y.Val));
            }
            start = end;
        }
    }

    private static void InsertionSort(KeyVal16* items, nuint count, bool byValue)
    {
        for (var i = (nuint)1; i < count; i++)
        {
            var v = items[i];
            var j = i;
            while (j > 0 && (byValue ? v.Val < items[j - 1].Val : Less(v, items[j - 1])))
            {
                items[j] = items[j - 1];
                j--;
            }
            items[j] = v;
        }
    }

    /// <summary>The game's order of two keys: by the int, then by the qword.</summary>
    private static bool Less(KeyVal16 a, KeyVal16 b) => a.Key != b.Key ? a.Key < b.Key : a.Val < b.Val;

    /// <summary>Merges two sorted runs into <paramref name="to"/>: of two equal keys the first run's goes first.</summary>
    private static void Merge(KeyVal16* aFirst, KeyVal16* aLast, KeyVal16* bFirst, KeyVal16* bLast, KeyVal16* to)
    {
        while (aFirst != aLast && bFirst != bLast)
        {
            if (Less(*bFirst, *aFirst)) *to++ = *bFirst++;
            else *to++ = *aFirst++;
        }
        while (aFirst != aLast) *to++ = *aFirst++;
        while (bFirst != bLast) *to++ = *bFirst++;
    }
}
