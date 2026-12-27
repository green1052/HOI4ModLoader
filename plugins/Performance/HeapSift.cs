using System.Runtime.Intrinsics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Four of the game's binary heaps sift an entry down by swapping it with the child that comes out first at every
/// level, so each level writes it twice. Here the entry is held aside, the children move up over it, and it is
/// written once where it stops. The orders are the game's own, so the heaps come out the same. A supply entry of
/// 32 bytes comes out first by the low bit of its byte at 0x1E being off, then by the top bit of 0x1D being off and
/// the int64 at 0 being the greater (in either order: two heaps), then by bit 5 of 0x1D being on, and by the int64
/// at 8, the byte at 0x1C and the word at 0x18 being the smaller. An eight-byte entry goes by its low 32 bits, the
/// smaller first. The pathfinder's 32-byte entry goes by the int64 at 0, the greater first, then by bit 2 of its
/// byte at 0x19 being on, and the words at 0x16 and 0x10 being the smaller.
/// </summary>
internal sealed unsafe class HeapSift
{
    [Function(CallingConventions.Microsoft)] internal delegate void SiftFn(nint heap, int index);

    private const int Size = 0x0C, Stride = 32;

    private IHook<SiftFn>? _flag, _distance, _eight, _pathfinder;

    /// <summary>Installs the four sifts, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the supply heap's sift by the flag", () => _flag = Patches.Hook<SiftFn>(Sig.Function(Sig.Find(Signatures.SupplySiftByFlag)).Begin, SupplyByFlag));
        Part.Try(log, "the supply heap's sift by the distance", () => _distance = Patches.Hook<SiftFn>(Sig.Function(Sig.Find(Signatures.SupplySiftByDistance)).Begin, SupplyByDistance));
        Part.Try(log, "the eight-byte heap's sift", () => _eight = Patches.Hook<SiftFn>(Sig.Find(Signatures.Heap8Sift), EightByLowBits));
        Part.Try(log, "the pathfinder heap's sift", () => _pathfinder = Patches.Hook<SiftFn>(Sig.Find(Signatures.Heap32Sift), PathfinderByCost));
    }

    private static void SupplyByFlag(nint heap, int index) => Supply((byte*)*(nint*)heap, *(int*)(heap + Size), index, true);
    private static void SupplyByDistance(nint heap, int index) => Supply((byte*)*(nint*)heap, *(int*)(heap + Size), index, false);
    private static void EightByLowBits(nint heap, int index) => Eight((ulong*)*(nint*)heap, *(int*)(heap + Size), index);
    private static void PathfinderByCost(nint heap, int index) => Pathfinder((byte*)*(nint*)heap, *(int*)(heap + Size), index);

    /// <summary>An entry of 32 bytes, moved as two 16-byte halves.</summary>
    private struct Entry
    {
        internal Vector128<byte> First, Second;
    }

    /// <summary>Sifts the entry at <paramref name="index"/> of a supply heap of <paramref name="size"/> entries; <paramref name="flagFirst"/> is the heap's order of its two first keys.</summary>
    internal static void Supply(byte* entries, int size, int index, bool flagFirst)
    {
        if ((uint)index >= (uint)size) return;
        var left = index * 2 + 1;
        if (left >= size) return;
        var hole = *(Entry*)(entries + Stride * index);
        var at = entries + Stride * index;
        while (left + 1 < size)
        {
            var first = entries + Stride * left;
            var best = SupplyFirst(first, first + Stride, flagFirst) ? first : first + Stride;
            if (SupplyFirst((byte*)&hole, best, flagFirst)) break;
            *(Entry*)at = *(Entry*)best;
            at = best;
            left = (int)((at - entries) / Stride) * 2 + 1;
        }
        if (left < size && !SupplyFirst((byte*)&hole, entries + Stride * left, flagFirst))
        {
            *(Entry*)at = *(Entry*)(entries + Stride * left);
            at = entries + Stride * left;
        }
        *(Entry*)at = hole;
    }

    /// <summary>Whether the supply entry at <paramref name="p"/> comes out before the one at <paramref name="q"/>.</summary>
    internal static bool SupplyFirst(byte* p, byte* q, bool flagFirst)
    {
        if ((p[0x1E] & 1) != (q[0x1E] & 1)) return (p[0x1E] & 1) == 0;
        if (flagFirst && (p[0x1D] >> 7) != (q[0x1D] >> 7)) return (p[0x1D] >> 7) == 0;
        if (*(long*)p != *(long*)q) return *(long*)p > *(long*)q;
        if (!flagFirst && (p[0x1D] >> 7) != (q[0x1D] >> 7)) return (p[0x1D] >> 7) == 0;
        if (((p[0x1D] >> 5) & 1) != ((q[0x1D] >> 5) & 1)) return ((p[0x1D] >> 5) & 1) != 0;
        if (*(long*)(p + 8) != *(long*)(q + 8)) return *(long*)(p + 8) < *(long*)(q + 8);
        if (p[0x1C] != q[0x1C]) return p[0x1C] < q[0x1C];
        return *(ushort*)(p + 0x18) < *(ushort*)(q + 0x18);
    }

    /// <summary>Sifts the eight-byte entry at <paramref name="index"/> down a heap of <paramref name="size"/> entries, by its low 32 bits.</summary>
    internal static void Eight(ulong* entries, int size, int index)
    {
        var left = index * 2 + 1;
        if (left >= size) return;
        var item = entries[index];
        var key = (uint)item;
        var at = index;
        while (left + 1 < size)
        {
            var first = entries[left];
            var second = entries[left + 1];
            if (key < (uint)first && key < (uint)second)
            {
                entries[at] = item;
                return;
            }
            var byFirst = (uint)first < (uint)second;
            entries[at] = byFirst ? first : second;
            at = byFirst ? left : left + 1;
            left = at * 2 + 1;
        }
        if (left < size && key >= (uint)entries[left])
        {
            entries[at] = entries[left];
            at = left;
        }
        entries[at] = item;
    }

    /// <summary>Sifts the pathfinder's entry at <paramref name="index"/> down a heap of <paramref name="size"/> entries: the greater comes out first.</summary>
    internal static void Pathfinder(byte* entries, int size, int index)
    {
        var left = index * 2 + 1;
        if (left >= size) return;
        var item = *(Entry*)(entries + Stride * index);
        var at = entries + Stride * index;
        while (left + 1 < size)
        {
            var first = entries + Stride * left;
            if (Greater((byte*)&item, first) && Greater((byte*)&item, first + Stride)) break;
            var best = Greater(first, first + Stride) ? first : first + Stride;
            *(Entry*)at = *(Entry*)best;
            at = best;
            left = (int)((at - entries) / Stride) * 2 + 1;
        }
        if (left < size && !Greater((byte*)&item, entries + Stride * left))
        {
            *(Entry*)at = *(Entry*)(entries + Stride * left);
            at = entries + Stride * left;
        }
        *(Entry*)at = item;
    }

    /// <summary>Whether the pathfinder's 32-byte entry at <paramref name="p"/> is the greater: its int64 at 0, then bit 2 of its byte at 0x19, then the smaller word at 0x16, then at 0x10.</summary>
    internal static bool Greater(byte* p, byte* q)
    {
        var cost = *(long*)p;
        var other = *(long*)q;
        if (cost != other) return cost > other;
        var bit = (p[0x19] >> 2) & 1;
        var otherBit = (q[0x19] >> 2) & 1;
        if (bit != otherBit) return bit > otherBit;
        var word = *(ushort*)(p + 0x16);
        var otherWord = *(ushort*)(q + 0x16);
        return word == otherWord ? *(ushort*)(p + 0x10) < *(ushort*)(q + 0x10) : word < otherWord;
    }
}
