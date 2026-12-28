using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The supply search on paper. The oracle is the game's own search, written out straight from its code: a binary
/// heap of 32-byte nodes sifted by swaps, the comparator's branches, a binary search for a province's hub three times
/// over, and the naval lists walked whole for every port. The engine runs on a second world made from the same seed,
/// and every byte it leaves (the hubs, the two hash maps' buckets and headers, the list, the counts) is compared to
/// the oracle's. The worlds are made at random with few distinct values, so ties, blocked routes, unreachable
/// provinces, ports, duplicate hubs and equal heap entries are all over them.
/// </summary>
public unsafe class SupplySearchTests
{
    private const int Hub = 0xE8, Edge = 0xA0, Outer = 0x30;

    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    // ---- what the game's four functions do in a test: plain models the oracle and the engine share (called only through the pointers) ----

    private static readonly SupplySearch.Calls Model = new() { HubCost = &ModelHubCost, Push = &ModelPush, Emplace24 = &ModelEmplace24, Emplace12 = &ModelEmplace12 };

    [UnmanagedCallersOnly] private static long* ModelHubCost(byte* system, long* result, long pair)
    {
        var province = (int)pair;
        var type = (int)(pair >> 32);
        *result = (province * 131 + type * 17) % 219 * 1000L - 90000;
        return result;
    }

    [UnmanagedCallersOnly] private static void ModelPush(byte* array, int* value)
    {
        var size = *(int*)(array + 0x0C);
        var capacity = *(int*)(array + 8);
        if (size == capacity)
        {
            var grown = Math.Max(4, capacity * 2);
            *(byte**)array = (byte*)NativeMemory.Realloc(*(byte**)array, (nuint)(grown * 4));
            *(int*)(array + 8) = grown;
        }
        ((int*)*(byte**)array)[size] = *value;
        *(int*)(array + 0x0C) = size + 1;
    }

    [UnmanagedCallersOnly] private static byte* ModelEmplace24(byte* map, byte* result, uint hash, int* key, long* value) => Emplace(map, result, hash, key, (byte*)value, 24, 4, 8, 16, sizeof(long));
    [UnmanagedCallersOnly] private static byte* ModelEmplace12(byte* map, byte* result, uint hash, int* key, int* value) => Emplace(map, result, hash, key, (byte*)value, 12, 0, 4, 8, sizeof(int));

    /// <summary>
    /// A Robin Hood insertion over the game's map layout (buckets at +8, the size at +0x10, the mask at +0x14, the
    /// most probe steps at +0x18, the most load at +0x1C), as the game's TryEmplace goes: the entry moves on while
    /// the slot's entry is as rich or richer and takes the slot of a poorer one; the table grows when the next entry
    /// would pass the load or the probe its steps.
    /// </summary>
    private static byte* Emplace(byte* map, byte* result, uint hash, int* key, byte* value, int size, int pslAt, int keyAt, int valueAt, int valueBytes)
    {
        var entry = stackalloc byte[24];
        NativeMemory.Clear(entry, 24);
        new ReadOnlySpan<byte>((byte*)key, 4).CopyTo(new Span<byte>(entry + keyAt, 4));
        new ReadOnlySpan<byte>(value, valueBytes).CopyTo(new Span<byte>(entry + valueAt, valueBytes));
        if (size == 24) *(uint*)entry = hash;
        if ((float)(*(int*)(map + 0x10) + 1) / *(int*)(map + 0x14) > *(float*)(map + 0x1C)) Grow(map, size, pslAt, keyAt);
        var outcome = Insert(*(byte**)(map + 8), *(int*)(map + 0x14), map[0x18], hash, entry, size, pslAt, keyAt, out var bucket);
        if (outcome == 2)
        {
            Grow(map, size, pslAt, keyAt);
            outcome = Insert(*(byte**)(map + 8), *(int*)(map + 0x14), map[0x18], hash, entry, size, pslAt, keyAt, out bucket);
            if (outcome == 2) throw new InvalidOperationException("the model's table does not hold its entries");
        }
        if (outcome == 0) *(int*)(map + 0x10) += 1;
        ((byte**)result)[0] = bucket;
        result[8] = outcome == 0 ? (byte)1 : (byte)0;
        return result;
    }

    /// <summary>The table twice over, everything in it placed anew.</summary>
    private static void Grow(byte* map, int size, int pslAt, int keyAt)
    {
        var buckets = *(byte**)(map + 8);
        var mask = *(int*)(map + 0x14);
        var maxPsl = map[0x18];
        var grownMask = mask * 2 + 1;
        var grown = (byte*)NativeMemory.AllocZeroed((nuint)((grownMask + 1 + 16) * size));
        for (var i = 0; i < (mask + 1 + maxPsl) * size; i += size)
        {
            if (buckets[i + pslAt] == 0) continue;
            var hash = size == 24 ? *(uint*)(buckets + i) : SupplySearch.Hash((uint)*(int*)(buckets + i + keyAt));
            if (Insert(grown, grownMask, 8, hash, buckets + i, size, pslAt, keyAt, out _) != 0) throw new InvalidOperationException("the model's grown table does not hold its entries");
        }
        NativeMemory.Free(buckets);
        *(byte**)(map + 8) = grown;
        *(int*)(map + 0x14) = grownMask;
    }

    /// <summary>0: placed; 1: the key is there already; 2: the probe would pass <paramref name="maxPsl"/> steps. <paramref name="bucket"/> is where it stopped.</summary>
    private static int Insert(byte* buckets, int mask, int maxPsl, uint hash, byte* entry, int size, int pslAt, int keyAt, out byte* bucket)
    {
        var carried = stackalloc byte[24];
        var other = stackalloc byte[24];
        new ReadOnlySpan<byte>(entry, size).CopyTo(new Span<byte>(carried, size));
        var psl = 1;
        var at = buckets + (hash & (uint)mask) * (uint)size;
        for (;;)
        {
            var slotPsl = at[pslAt];
            if (slotPsl == 0)
            {
                carried[pslAt] = (byte)psl;
                new Span<byte>(carried, size).CopyTo(new Span<byte>(at, size));
                bucket = at;
                return 0;
            }
            if (*(int*)(at + keyAt) == *(int*)(entry + keyAt))
            {
                bucket = at;
                return 1;
            }
            if (slotPsl < psl)
            {
                new Span<byte>(at, size).CopyTo(new Span<byte>(other, size));
                carried[pslAt] = (byte)psl;
                new Span<byte>(carried, size).CopyTo(new Span<byte>(at, size));
                new Span<byte>(other, size).CopyTo(new Span<byte>(carried, size));
                psl = slotPsl;
            }
            at += size;
            if (++psl > maxPsl)
            {
                bucket = null;
                return 2;
            }
        }
    }

    // ---- the game's search ----


    /// <summary>A node as the game's heap holds it: 32 bytes.</summary>
    private struct Node
    {
        public long V0, V8, V10;
        public ushort Id, Parent;
        public byte B1c, B1d, B1e, B1f;
    }

    /// <summary>
    /// The game's comparator as its branches go (the first entry in r8, the second in rdx): true when the first comes
    /// out first. Each key is a compare that goes on when equal and otherwise answers with a bit of both; the two
    /// searches differ only in where the int64 at 0 is compared.
    /// </summary>
    private static bool GameBefore(ref Node p, ref Node q, bool flagFirst)
    {
        var pe = (byte)(p.B1e & 1);
        var qe = (byte)(q.B1e & 1);
        if (pe != qe) return ((pe ^ 1) & qe) != 0;
        if (flagFirst) return DistanceAfterFlag(ref p, ref q);
        if (p.V0 != q.V0) return p.V0 > q.V0;
        return TopBitOnward(ref p, ref q);
    }

    private static bool DistanceAfterFlag(ref Node p, ref Node q)
    {
        var p7 = (byte)(p.B1d >> 7);
        var q7 = (byte)(q.B1d >> 7);
        if (p7 != q7) return ((p7 ^ 1) & q7) != 0;
        if (p.V0 != q.V0) return p.V0 > q.V0;
        return TopBitOnward(ref p, ref q);
    }

    private static bool TopBitOnward(ref Node p, ref Node q)
    {
        var p7 = (byte)(p.B1d >> 7);
        var q7 = (byte)(q.B1d >> 7);
        if (p7 != q7) return ((p7 ^ 1) & q7) != 0;
        var p5 = (byte)((p.B1d >> 5) & 1);
        var q5 = (byte)((q.B1d >> 5) & 1);
        if (p5 != q5) return ((q5 ^ 1) & p5) != 0;
        if (p.V8 != q.V8) return p.V8 < q.V8;
        if (p.B1c != q.B1c) return p.B1c < q.B1c;
        return p.Id < q.Id;
    }

    /// <summary>What TryEmplace hands back: the bucket and whether it was filled.</summary>
    private struct Emplaced { public byte* Bucket; public byte Inserted; }

    /// <summary>The game's sift-down of its heap as it is written: the entry swaps down with the child that comes out first.</summary>
    private static void SiftDown(List<Node> heap, int index, Func<Node, Node, bool> first)
    {
        var left = index * 2 + 1;
        if (left >= heap.Count) return;
        var hole = index;
        while (left + 1 < heap.Count)
        {
            if (first(heap[hole], heap[left]) && first(heap[hole], heap[left + 1])) return;
            var best = first(heap[left], heap[left + 1]) ? left : left + 1;
            (heap[hole], heap[best]) = (heap[best], heap[hole]);
            hole = best;
            left = hole * 2 + 1;
        }
        if (left < heap.Count)
        {
            if (first(heap[hole], heap[left])) return;
            (heap[hole], heap[left]) = (heap[left], heap[hole]);
        }
    }

    /// <summary>The game's sift-up: the entry swaps with its parent as long as the parent does not come out before it.</summary>
    private static void SiftUp(List<Node> heap, int index, Func<Node, Node, bool> first)
    {
        while (index > 0)
        {
            var parent = (index - 1) / 2;
            if (first(heap[parent], heap[index])) return;
            (heap[parent], heap[index]) = (heap[index], heap[parent]);
            index = parent;
        }
    }

    /// <summary>The game's lookup of a province in the graph's outer map: Robin Hood by the probe steps, and the end slot does not count.</summary>
    private static byte* OuterLookup(World w, int province)
    {
        var buckets = *(byte**)(w.Graph + 0xF0);
        var mask = *(int*)(w.Graph + 0xFC);
        var end = buckets + (mask + 1 + w.Graph[0x100]) * Outer;
        var bucket = buckets + (mask & (int)SupplySearch.Hash((uint)province)) * Outer;
        if (bucket[4] < 1) return null;
        for (var psl = 1; ; psl++)
        {
            if (*(int*)(bucket + 8) == province) return bucket != end ? bucket : null;
            bucket += Outer;
            if (psl >= bucket[4]) return null;
        }
    }

    /// <summary>The game's lookup of a province's hub: a lower bound over the sorted (province, hub) pairs.</summary>
    private static int LowerBound(World w, int province)
    {
        var pairs = (int*)w.HubMap;
        var lo = 0;
        var hi = w.HubMapCount;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (pairs[2 * mid] < province) lo = mid + 1;
            else hi = mid;
        }
        return lo < w.HubMapCount && pairs[2 * lo] == province ? pairs[2 * lo + 1] : -1;
    }

    /// <summary>
    /// The game's search. With <paramref name="indexed"/> it keeps the reference project's heap instead of the game's:
    /// one entry per province, a better node moves its entry up and an equal one only replaces the node the entry
    /// settles with.
    /// </summary>
    private static void Game(World w, bool flagFirst, bool indexed = false)
    {
        var n = w.Provinces;
        var vis = new byte[n];
        var best = new Node[n];
        var heap = new List<Node>();
        var offered = new List<int>();
        var place = indexed ? Enumerable.Repeat(-1, n).ToArray() : null;
        bool First(Node a, Node b) => GameBefore(ref a, ref b, flagFirst);
        void Offer(int v, Node cand)
        {
            var reached = (vis[v] & 1) != 0;
            if (reached && First(best[v], cand)) return;
            if (indexed && reached)
            {
                var better = First(cand, best[v]);
                best[v] = cand;
                if (better)
                {
                    heap[place![v]] = cand;
                    SiftUp(heap, place[v], First);
                    for (var i = 0; i < heap.Count; i++) place[heap[i].Id] = i;
                }
                return;
            }
            vis[v] |= 1;
            best[v] = cand;
            offered.Add(v);
        }

        var start = *(Node*)w.Start;
        start.B1e &= 0xFE;
        vis[start.Id] |= 1;
        best[start.Id] = start;
        heap.Add(start);
        if (indexed) place![start.Id] = 0;
        *(int*)(w.Work + 0x154) = 0;
        *(int*)(w.Work + 0x144) = 0;
        while (heap.Count > 0)
        {
            var cur = heap[0];
            if (heap.Count > 1)
            {
                heap[0] = heap[^1];
                heap.RemoveAt(heap.Count - 1);
                SiftDown(heap, 0, First);
                if (indexed) for (var i = 0; i < heap.Count; i++) place![heap[i].Id] = i;
            }
            else heap.Clear();
            if (indexed) cur = best[cur.Id];
            var u = cur.Id;
            if ((vis[u] & 2) != 0) continue;
            *(int*)(w.Work + 0x144) += 1;

            var hubIndex = LowerBound(w, u);
            var hub = hubIndex >= 0 ? w.Hubs + hubIndex * Hub : null;
            long cost48;
            if (hub != null && *(int*)(hub + 0x80) <= 0)
            {
                var id = (int)u;
                var count = *(int*)(w.System + 0x16C);
                for (var i = 0; i < count; i++)
                    if (*(int*)(*(byte**)(w.System + 0x160) + 4 * i) == id)
                    {
                        Model.Push(w.Work + 0x148, &id);
                        break;
                    }
                *(long*)(hub + 0x78) = cur.V0;
                *(long*)(hub + 0x18) = cur.V0;
                *(long*)(hub + 0x38) = *(long*)(hub + 0x40) = *(long*)(hub + 0x10) - *(long*)(hub + 0x48) + *(long*)(hub + 0x18);
                *(long*)(hub + 0x20) = cur.V10;
                long cost = 0;
                Model.HubCost(w.System, &cost, *(long*)(hub + 4));
                cost48 = cost;
                *(long*)(hub + 0x48) = cost;
                *(long*)(hub + 0x38) = *(long*)(hub + 0x40) = *(long*)(hub + 0x10) - cost + *(long*)(hub + 0x18);
                *(int*)(hub + 0x90) = cur.B1c;
                *(int*)(hub + 0x94) = cur.B1d & 0x1F;
                *(long*)(hub + 0x88) = cur.V8;
                *(long*)(hub + 0x98) = unchecked(cur.B1c * 100000L * w.Globals[0]) / 100000 + unchecked(cur.V8 * w.Globals[1]) / 100000;
            }
            else
            {
                cost48 = hub != null ? *(long*)(hub + 0x48) : 0;
                var province = (int)u;
                var distance = cur.V0;
                var found = new Emplaced();
                Model.Emplace24(w.Work, (byte*)&found, SupplySearch.Hash(u), &province, &distance);
                if (found.Inserted == 0) *(long*)(found.Bucket + 0x10) = distance;
            }
            {
                var province = (int)u;
                var parent = (int)cur.Parent;
                var found = new Emplaced();
                Model.Emplace12(w.Work + 0x20, (byte*)&found, SupplySearch.Hash(u), &province, &parent);
            }
            vis[u] |= 2;
            offered.Clear();

            // The rail routes from this province's hub.
            var outer = OuterLookup(w, u);
            if (outer != null)
            {
                var edges = *(byte**)(outer + 0x18);
                var total = *(int*)(outer + 0x24) + 1 + outer[0x28];
                for (var e = 0; e < total; e++)
                {
                    var edge = edges + e * Edge;
                    if (edge[4] == 0) continue;
                    var v = *(ushort*)(edge + 0x92);
                    if ((vis[v] & 2) != 0) continue;
                    var required = *(int*)(edge + 0x54);
                    if (required > 0)
                    {
                        var requirements = *(int**)(edge + 0x48);
                        var blocked = false;
                        for (var k = 0; k < required; k++)
                            if (w.Allow[requirements[k]] == 0)
                            {
                                blocked = true;
                                break;
                            }
                        if (blocked) continue;
                    }
                    var capacity = *(long*)(edge + 0x80);
                    Node cand = default;
                    cand.V0 = (cur.V0 < capacity ? cur.V0 : capacity) - cost48;
                    cand.V8 = cur.V8;
                    cand.V10 = cur.V10 + cost48;
                    cand.Id = v;
                    cand.Parent = u;
                    cand.B1c = unchecked((byte)(cur.B1c + edge[0x1C]));
                    cand.B1d = (byte)((edge[0x96] & 0x1F) | (edge[0x98] != 0 || (cur.B1d & 0x20) != 0 ? 0x20 : 0) | (edge[0x99] != 0 || (cur.B1d & 0x40) != 0 ? 0x40 : 0) | (cur.B1d & 0x80));
                    cand.B1e = cur.B1e;
                    Offer(v, cand);
                }
            }

            // The naval routes from this province when its hub is a port with a zone: both lists, whole.
            if (hub != null && *(int*)(hub + 8) == 3)
            {
                var zoneRaw = w.Zone[u];
                var sourceZone = zoneRaw >= 0 ? zoneRaw : w.ZoneOf[u];
                if (sourceZone >= 0)
                {
                    var sourceCapacity = unchecked(*(long*)(hub + 0x50) * w.Globals[2]) / 100000 + w.Globals[3];
                    var sourceFlag = (cur.B1e & 1) != 0 || zoneRaw < 0;
                    var sourceRegion = w.RegionOf[sourceZone];
                    for (var ni = 0; ni < w.NavalHubCount; ni++)
                    {
                        var target = w.Hubs + w.NavalHubAt(ni) * Hub;
                        var v = *(int*)(target + 4);
                        if ((vis[v] & 2) != 0) continue;
                        var targetRaw = w.Zone[v];
                        var targetZone = targetRaw >= 0 ? targetRaw : w.ZoneOf[v];
                        if (targetZone < 0 || w.RegionOf[targetZone] != sourceRegion) continue;
                        var targetFlag = targetRaw < 0 || zoneRaw != targetRaw;
                        var targetCapacity = unchecked(*(long*)(target + 0x50) * w.Globals[2]) / 100000 + w.Globals[3];
                        var capacity = Math.Min(sourceCapacity, targetCapacity);
                        if (capacity < w.Globals[4]) capacity = w.Globals[4];
                        var targetCost = *(long*)(target + 0x48);
                        Node cand = default;
                        cand.V0 = (cur.V0 < capacity ? cur.V0 : capacity) - targetCost;
                        cand.V8 = cur.V8;
                        cand.V10 = cur.V10 + targetCost;
                        cand.Id = (ushort)v;
                        cand.Parent = u;
                        cand.B1c = cur.B1c;
                        cand.B1d = (byte)(cur.B1d | 0x80);
                        cand.B1e = (byte)(sourceFlag || targetFlag ? 1 : 0);
                        if ((vis[v] & 1) != 0 && First(best[v], cand)) continue;
                        var seaDistance = 0u;
                        if (u != v)
                        {
                            var from = w.SeaOf[u];
                            var to = w.SeaOf[v];
                            if (from < 0 || to < 0) seaDistance = 0xFFFF;
                            else
                            {
                                var low = Math.Min(from, to);
                                seaDistance = w.Matrix[unchecked(low * w.SeaWidth - ((low * (low - 1)) >> 1) - low + (from ^ to ^ low))];
                            }
                        }
                        cand.V8 = unchecked(cur.V8 + seaDistance * 100000L);
                        if ((vis[v] & 1) != 0 && First(best[v], cand)) continue;
                        Offer(v, cand);
                    }
                }
            }

            foreach (var v in offered)
            {
                heap.Add(best[v]);
                SiftUp(heap, heap.Count - 1, First);
                if (indexed) for (var i = 0; i < heap.Count; i++) place![heap[i].Id] = i;
            }
        }
    }

    // ---- the worlds ----

    /// <summary>A search's inputs in the game's layout, and every byte of its outputs.</summary>
    private sealed class World : IDisposable
    {
        private readonly List<nint> _blocks = [];
        public int Provinces, HubCount, HubMapCount, SeaWidth, List1Count, List2Count;
        public byte* Work, Graph, System, Start, Sea, Hubs, HubMap, List1, List2, Allow;
        public short* Zone, ZoneOf, SeaOf;
        public ushort* RegionOf, Matrix;
        public long* Globals;
        public byte** SeaSlot;

        public void* New(int bytes)
        {
            var block = NativeMemory.AllocZeroed((nuint)bytes);
            _blocks.Add((nint)block);
            return block;
        }

        public SupplySearch.Calls Calls(bool flagFirst) => new()
        {
            FlagFirst = flagFirst, HubCost = Model.HubCost, Push = Model.Push, Emplace24 = Model.Emplace24, Emplace12 = Model.Emplace12,
            SeaDistances = SeaSlot, HubCostA = Globals, HubCostB = Globals + 1, NavalMul = Globals + 2, NavalAdd = Globals + 3, NavalMin = Globals + 4,
        };

        public bool Search(bool flagFirst, SupplyWitness? witness = null) => SupplySearch.Search(Calls(flagFirst), Work, Graph, System, Start, Provinces, witness);

        /// <summary>The hubs of the two naval lists, in their order.</summary>
        public int NavalHubCount => List1Count + List2Count;
        public int NavalHubAt(int i) => i < List1Count ? *(int*)(List1 + 8 * i + 4) : *(int*)(List2 + 4 * (i - List1Count));

        /// <summary>
        /// Every byte the search leaves, by part: the two maps (their header without the pointer, then every slot up
        /// to the end of the probe area), the counts with the list's room, the list's entries, the hubs.
        /// </summary>
        public List<(string Part, byte[] Bytes)> Snapshot()
        {
            var parts = new List<(string, byte[])>();
            byte[] Bytes(byte* at, int count) => new ReadOnlySpan<byte>(at, count).ToArray();
            for (var map = 0; map < 2; map++)
            {
                var header = Work + (map == 0 ? 0 : 0x20);
                var entry = map == 0 ? 24 : 12;
                var mask = *(int*)(header + 0x14);
                var maxPsl = header[0x18];
                parts.Add(($"map{map} header", Bytes(header + 0x10, 0x10)));
                parts.Add(($"map{map} buckets", Bytes(*(byte**)(header + 8), (mask + 1 + maxPsl) * entry)));
            }
            parts.Add(("settled", Bytes(Work + 0x144, 4)));
            parts.Add(("list room and size", Bytes(Work + 0x150, 8)));
            if (*(int*)(Work + 0x154) > 0 && *(byte**)(Work + 0x148) != null) parts.Add(("list", Bytes(*(byte**)(Work + 0x148), 4 * *(int*)(Work + 0x154))));
            parts.Add(("hubs", Bytes(Hubs, HubCount * Hub)));
            return parts;
        }

        public void Dispose()
        {
            // The maps and the list grew on their own: their buffers are read before the work goes back, as another may take its place at once.
            var distances = *(byte**)(Work + 8);
            var predecessors = *(byte**)(Work + 0x28);
            var list = *(byte**)(Work + 0x148);
            foreach (var block in _blocks) NativeMemory.Free((void*)block);
            NativeMemory.Free(distances);
            NativeMemory.Free(predecessors);
            NativeMemory.Free(list);
        }
    }

    /// <summary>
    /// A world from a seed, in the game's layout: values from small sets, so that ties are everywhere. A dense one has
    /// hundreds of provinces, each with up to 32 rail routes, so that a search offers more than 4096 nodes and the
    /// scratch grows while it runs; a roomy one starts with wide hash maps, so that a search does not grow them.
    /// </summary>
    private static World Make(int seed, bool dense = false, bool roomy = false)
    {
        var random = new Random(seed);
        var w = new World { Provinces = dense ? random.Next(300, 900) : random.Next(6, 240) };
        var n = w.Provinces;
        T Pick<T>(params T[] values) => values[random.Next(values.Length)];
        void Garbage(byte* at, int count) => random.NextBytes(new Span<byte>(at, count));

        w.Work = (byte*)w.New(0x300);
        w.Graph = (byte*)w.New(0x108);
        w.System = (byte*)w.New(0x180);
        w.Start = (byte*)w.New(32);
        w.Sea = (byte*)w.New(0x300);
        w.SeaSlot = (byte**)w.New(8);
        *w.SeaSlot = w.Sea;
        w.Globals = (long*)w.New(40);
        w.Globals[0] = Pick(-200000L, -50000L, 0L, 50000L, 120000L, 1000000L, long.MaxValue / 4);
        w.Globals[1] = Pick(-100000L, 0L, 50000L, 99999L, 300000L, long.MinValue / 4);
        w.Globals[2] = Pick(0L, 50000L, 100000L, 150000L, 200000L);
        w.Globals[3] = Pick(-200000L, 0L, 100000L, 200000L);
        w.Globals[4] = Pick(0L, 100000L, 250000L);

        w.Allow = (byte*)w.New(n);
        for (var i = 0; i < n; i++) w.Allow[i] = random.Next(4) == 0 ? (byte)0 : (byte)1;

        var zones = random.Next(1, 5);
        var regions = random.Next(1, 4);
        w.SeaWidth = random.Next(1, 6);
        w.Zone = (short*)w.New(2 * n);
        w.ZoneOf = (short*)w.New(2 * n);
        w.RegionOf = (ushort*)w.New(2 * zones);
        w.SeaOf = (short*)w.New(2 * n);
        w.Matrix = (ushort*)w.New(2 * w.SeaWidth * w.SeaWidth);
        for (var i = 0; i < n; i++)
        {
            w.Zone[i] = (short)random.Next(-1, zones);
            w.ZoneOf[i] = (short)random.Next(-1, zones);
            w.SeaOf[i] = (short)random.Next(-1, w.SeaWidth);
        }
        for (var z = 0; z < zones; z++) w.RegionOf[z] = (ushort)random.Next(regions);
        for (var m = 0; m < w.SeaWidth * w.SeaWidth; m++) w.Matrix[m] = (ushort)Pick(0, 0, 1, 2, 7, 100, 65535);
        *(short**)(w.Sea + 0x2C0) = w.SeaOf;
        *(int*)(w.Sea + 0x2A0) = w.SeaWidth;
        *(ushort**)(w.Sea + 0x2A8) = w.Matrix;

        // The hubs: records full of bytes that must stay, with the fields the search reads and writes.
        w.HubCount = random.Next(0, Math.Min(n, dense ? 300 : 10) + 1);
        w.Hubs = (byte*)w.New(Math.Max(1, w.HubCount) * Hub);
        Garbage(w.Hubs, w.HubCount * Hub);
        var map = new List<(int Province, int Index)>();
        for (var h = 0; h < w.HubCount; h++)
        {
            var hub = w.Hubs + h * Hub;
            var province = random.Next(n);
            *(int*)(hub + 4) = province;
            *(int*)(hub + 8) = Pick(1, 2, 3, 3);
            *(long*)(hub + 0x10) = Pick(0L, 100000L, 200000L, -50000L);
            *(long*)(hub + 0x48) = Pick(0L, 10000L, 20000L);
            *(long*)(hub + 0x50) = Pick(0L, 100000L, 300000L);
            *(int*)(hub + 0x80) = Pick(-1, 0, 0, 1);
            map.Add((province, h));
        }
        // Sometimes the same province is in twice: the game's search takes the first of the two.
        if (map.Count > 1 && random.Next(3) == 0) map[^1] = (map[0].Province, map[^1].Index);
        // Sometimes an entry names no hub at all.
        if (map.Count > 0 && random.Next(5) == 0) map[random.Next(map.Count)] = (map[random.Next(map.Count)].Province, -1 - random.Next(3));
        map.Sort((a, b) => a.Province.CompareTo(b.Province));
        w.HubMap = (byte*)w.New(Math.Max(1, map.Count) * 8);
        w.HubMapCount = map.Count;
        for (var i = 0; i < map.Count; i++)
        {
            *(int*)(w.HubMap + 8 * i) = map[i].Province;
            *(int*)(w.HubMap + 8 * i + 4) = map[i].Index;
        }

        // The naval lists: (tag, hub) pairs and hubs alone.
        w.List1Count = w.HubCount > 0 ? random.Next(0, 7) : 0;
        w.List2Count = w.HubCount > 0 ? random.Next(0, 7) : 0;
        w.List1 = (byte*)w.New(Math.Max(1, w.List1Count) * 8);
        w.List2 = (byte*)w.New(Math.Max(1, w.List2Count) * 4);
        for (var i = 0; i < w.List1Count; i++)
        {
            *(int*)(w.List1 + 8 * i) = random.Next();
            *(int*)(w.List1 + 8 * i + 4) = random.Next(w.HubCount);
        }
        for (var i = 0; i < w.List2Count; i++) *(int*)(w.List2 + 4 * i) = random.Next(w.HubCount);

        // The system's list of the local hubs' provinces.
        var listed = random.Next(0, 5);
        var system = (int*)w.New(Math.Max(1, listed) * 4);
        for (var i = 0; i < listed; i++) system[i] = random.Next(n);
        *(int**)(w.System + 0x160) = system;
        *(int*)(w.System + 0x16C) = listed;

        // The rail graph: an outer map of provinces to inner maps of routes, both Robin Hood with an end slot.
        var outerMask = dense ? 255 : Pick(3, 7, 15, 31);
        var outerMax = random.Next(0, 3);
        // The end slot's marker does not end a probe in the game: an empty one after it does.
        var outer = (byte*)w.New((outerMask + 1 + outerMax + 2) * Outer);
        var outerEnd = outer + (outerMask + 1 + outerMax) * Outer;
        outerEnd[4] = 0xFF;
        *(int*)(outerEnd + 8) = random.Next(2) == 0 ? random.Next(n) : -1;
        var mapped = 0;
        var order = Enumerable.Range(0, n).ToArray();
        random.Shuffle(order);
        foreach (var province in order)
        {
            if (random.Next(2) == 0) continue;
            var home = (int)(SupplySearch.Hash((uint)province) & (uint)outerMask);
            var slot = -1;
            for (var s = home; s <= outerMask + outerMax; s++)
                if (outer[s * Outer + 4] == 0)
                {
                    slot = s;
                    break;
                }
            if (slot < 0) continue;
            var innerMask = dense ? 31 : Pick(1, 3, 7);
            var innerMax = random.Next(0, 3);
            var total = innerMask + 1 + innerMax;
            var inner = (byte*)w.New((total + 1) * Edge);
            Garbage(inner, (total + 1) * Edge);
            for (var s = 0; s <= total; s++) inner[s * Edge + 4] = 0;
            inner[total * Edge + 4] = 0xFF;
            var places = Enumerable.Range(0, total).ToArray();
            random.Shuffle(places);
            var filled = 0;
            foreach (var place in places.Take(Math.Min(total, random.Next(0, dense ? 33 : 5))))
            {
                filled++;
                var edge = inner + place * Edge;
                edge[4] = (byte)random.Next(1, 256);
                // The fields the search reads are set here; the rest of the record stays random bytes.
                *(int**)(edge + 0x48) = null;
                *(int*)(edge + 0x54) = 0;
                edge[0x1C] = (byte)Pick(0, 1, 1, 2, 3, 255);
                if (random.Next(3) == 0)
                {
                    var requirements = (int*)w.New(8);
                    requirements[0] = random.Next(n);
                    requirements[1] = random.Next(n);
                    *(int**)(edge + 0x48) = requirements;
                    *(int*)(edge + 0x54) = random.Next(1, 3);
                }
                *(long*)(edge + 0x80) = Pick(0L, 50000L, 100000L, 100000L, 200000L, 300000L, -10000L, long.MaxValue, long.MinValue);
                *(ushort*)(edge + 0x92) = (ushort)random.Next(n);
                edge[0x96] = (byte)Pick(0, 1, 2, 3, 0x1F, 0xE0);
                edge[0x98] = (byte)Pick(0, 0, 1);
                edge[0x99] = (byte)Pick(0, 0, 1);
            }
            var at = outer + slot * Outer;
            *(uint*)at = SupplySearch.Hash((uint)province);
            at[4] = (byte)(slot - home + 1);
            *(int*)(at + 8) = province;
            *(byte**)(at + 0x18) = inner;
            *(int*)(at + 0x24) = innerMask;
            at[0x28] = (byte)innerMax;
            *(int*)(at + 0x20) = filled;
            mapped++;
        }
        *(byte**)(w.Graph + 0xF0) = outer;
        *(int*)(w.Graph + 0xF8) = mapped;
        *(int*)(w.Graph + 0xFC) = outerMask;
        w.Graph[0x100] = (byte)outerMax;

        // The work: what the search reads, the list of local hubs (empty, with or without room), and two empty maps.
        *(byte**)(w.Work + 0xB8) = w.Hubs;
        *(int*)(w.Work + 0xC4) = w.HubCount;
        *(byte**)(w.Work + 0xD0) = w.Allow;
        *(short**)(w.Work + 0x230) = w.Zone;
        *(int*)(w.Work + 0x23C) = n;
        *(short**)(w.Work + 0x248) = w.ZoneOf;
        *(int*)(w.Work + 0x254) = n;
        *(ushort**)(w.Work + 0x260) = w.RegionOf;
        *(byte**)(w.Work + 0x278) = w.List2;
        *(int*)(w.Work + 0x284) = w.List2Count;
        *(byte**)(w.Work + 0x2C0) = w.HubMap;
        *(int*)(w.Work + 0x2CC) = w.HubMapCount;
        *(byte**)(w.Work + 0x2F0) = w.List1;
        *(int*)(w.Work + 0x2FC) = w.List1Count;
        if (random.Next(2) == 0)
        {
            *(byte**)(w.Work + 0x148) = (byte*)NativeMemory.AllocZeroed(64);
            *(int*)(w.Work + 0x150) = 16;
        }
        *(int*)(w.Work + 0x154) = random.Next();
        *(int*)(w.Work + 0x144) = random.Next();
        for (var map12 = 0; map12 < 2; map12++)
        {
            var header = w.Work + (map12 == 0 ? 0 : 0x20);
            var mask = roomy ? 1023 : Pick(3, 7, 15);
            var entry = map12 == 0 ? 24 : 12;
            *(byte**)(header + 8) = (byte*)NativeMemory.AllocZeroed((nuint)((mask + 1 + 8) * entry));
            *(int*)(header + 0x10) = 0;
            *(int*)(header + 0x14) = mask;
            header[0x18] = 8;
            *(float*)(header + 0x1C) = 0.85f;
        }

        // The start node.
        Garbage(w.Start, 32);
        var start = (Node*)w.Start;
        start->V0 = Pick(100000L, 200000L, 300000L, 600000L, -5000L, long.MaxValue / 3, long.MinValue / 2);
        start->V8 = Pick(0L, 0L, 100000L, -100000L, 1L << 40, -(1L << 40));
        start->V10 = Pick(0L, 50000L, -70000L);
        start->Id = (ushort)random.Next(n);
        start->Parent = (ushort)random.Next(n);
        start->B1c = (byte)Pick(0, 1, 2, 7, 255);
        start->B1d = (byte)random.Next(256);
        start->B1e = (byte)random.Next(256);
        return w;
    }

    /// <summary>The first part where two worlds' bytes differ, or null when they are the same.</summary>
    private static string? Difference(List<(string Part, byte[] Bytes)> game, List<(string Part, byte[] Bytes)> ours)
    {
        if (game.Count != ours.Count) return $"{game.Count} parts against {ours.Count}";
        for (var i = 0; i < game.Count; i++)
        {
            var at = game[i].Bytes.AsSpan().CommonPrefixLength(ours[i].Bytes);
            if (at == game[i].Bytes.Length && at == ours[i].Bytes.Length) continue;
            var from = Math.Min(at, Math.Min(game[i].Bytes.Length, ours[i].Bytes.Length) - 4);
            return $"{game[i].Part} at {at:X} of {game[i].Bytes.Length:X}/{ours[i].Bytes.Length:X}: {Convert.ToHexString(game[i].Bytes.AsSpan(from, 4))} against {Convert.ToHexString(ours[i].Bytes.AsSpan(from, 4))}";
        }
        return null;
    }

    private static void Same(List<(string Part, byte[] Bytes)> game, List<(string Part, byte[] Bytes)> ours, string what) =>
        Assert.True(Difference(game, ours) is null, $"{what}: {Difference(game, ours)}");

    private static (World Game, World Ours) Pair(int seed)
    {
        var game = Make(seed);
        var ours = Make(seed);
        return (game, ours);
    }

    // ---- the tests ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatTheEngineWritesIsWhatTheGamesSearchWrites(bool flagFirst)
    {
        for (var seed = 0; seed < 400; seed++)
        {
            var (game, ours) = Pair(seed);
            using var cleanGame = game;
            using var cleanOurs = ours;
            Game(game, flagFirst);
            Assert.True(ours.Search(flagFirst), $"seed {seed}");
            Same(game.Snapshot(), ours.Snapshot(), $"seed {seed}, {(flagFirst ? "flag first" : "distance first")}");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DenseWorldsGrowTheScratchWhileTheSearchRuns(bool flagFirst)
    {
        // More than 4096 offered nodes: the records grow in the middle of the search, and those in the heap keep what they hold.
        for (var seed = 0; seed < 30; seed++)
        {
            var game = Make(seed, dense: true);
            var ours = Make(seed, dense: true);
            using var cleanGame = game;
            using var cleanOurs = ours;
            Game(game, flagFirst);
            Assert.True(ours.Search(flagFirst), $"seed {seed}");
            Same(game.Snapshot(), ours.Snapshot(), $"dense seed {seed}, {(flagFirst ? "flag first" : "distance first")}");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEntryThatNamesNoHubIsNoHub(bool flagFirst)
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var game = Make(seed);
            var ours = Make(seed);
            using var cleanGame = game;
            using var cleanOurs = ours;
            foreach (var w in new[] { game, ours })
            {
                // The first entry of the map names no hub; a second one for the same province is passed over, as the game's search does.
                *(int*)(w.HubMap + 4) = -1;
                if (w.HubMapCount > 1 && *(int*)(w.HubMap + 8) == *(int*)w.HubMap) *(int*)(w.HubMap + 12) = *(int*)(w.HubMap + 4 + 8);
            }
            Game(game, flagFirst);
            Assert.True(ours.Search(flagFirst), $"seed {seed}");
            Same(game.Snapshot(), ours.Snapshot(), $"seed {seed}");
        }
    }

    /// <summary>
    /// A world made by hand: no hubs and no ports, the start province 0 with 100000 to spend, and one rail route per
    /// line, in each province's map in the order given.
    /// </summary>
    private static World Manual(params (int From, int To, long Capacity, byte Hops)[] routes)
    {
        var w = new World { Provinces = routes.Max(r => r.To) + 1 };
        var n = w.Provinces;
        w.Work = (byte*)w.New(0x300);
        w.Graph = (byte*)w.New(0x108);
        w.System = (byte*)w.New(0x180);
        w.Start = (byte*)w.New(32);
        w.SeaSlot = (byte**)w.New(8);
        w.Sea = (byte*)w.New(0x300);
        w.Globals = (long*)w.New(40);
        w.Allow = (byte*)w.New(n);
        for (var i = 0; i < n; i++) w.Allow[i] = 1;
        w.Zone = (short*)w.New(2 * n);
        w.ZoneOf = (short*)w.New(2 * n);
        w.RegionOf = (ushort*)w.New(2);
        w.SeaOf = (short*)w.New(2 * n);
        for (var i = 0; i < n; i++) w.SeaOf[i] = -1;
        *(short**)(w.Sea + 0x2C0) = w.SeaOf;
        *w.SeaSlot = w.Sea;
        w.Hubs = (byte*)w.New(Hub);
        w.HubMap = (byte*)w.New(8);

        const int mask = 7;
        var outer = (byte*)w.New((mask + 1 + 1 + 2) * Outer);
        outer[(mask + 1 + 1) * Outer + 4] = 0xFF;
        foreach (var from in routes.Select(r => r.From).Distinct())
        {
            var own = routes.Where(r => r.From == from).ToArray();
            var inner = (byte*)w.New(own.Length * Edge);
            for (var e = 0; e < own.Length; e++)
            {
                var edge = inner + e * Edge;
                edge[4] = 1;
                edge[0x1C] = own[e].Hops;
                *(long*)(edge + 0x80) = own[e].Capacity;
                *(ushort*)(edge + 0x92) = (ushort)own[e].To;
            }
            var home = (int)(SupplySearch.Hash((uint)from) & mask);
            int slot;
            for (slot = home; outer[slot * Outer + 4] != 0; slot++) { }
            var at = outer + slot * Outer;
            *(uint*)at = SupplySearch.Hash((uint)from);
            at[4] = (byte)(slot - home + 1);
            *(int*)(at + 8) = from;
            *(byte**)(at + 0x18) = inner;
            *(int*)(at + 0x24) = own.Length - 1;
            at[0x28] = 0;
            *(int*)(at + 0x20) = own.Length;
        }
        *(byte**)(w.Graph + 0xF0) = outer;
        *(int*)(w.Graph + 0xFC) = mask;
        w.Graph[0x100] = 1;

        *(byte**)(w.Work + 0xB8) = w.Hubs;
        *(byte**)(w.Work + 0xD0) = w.Allow;
        *(short**)(w.Work + 0x230) = w.Zone;
        *(short**)(w.Work + 0x248) = w.ZoneOf;
        *(ushort**)(w.Work + 0x260) = w.RegionOf;
        for (var map = 0; map < 2; map++)
        {
            var header = w.Work + (map == 0 ? 0 : 0x20);
            var entry = map == 0 ? 24 : 12;
            *(byte**)(header + 8) = (byte*)NativeMemory.AllocZeroed((nuint)((3 + 1 + 8) * entry));
            *(int*)(header + 0x14) = 3;
            header[0x18] = 8;
            *(float*)(header + 0x1C) = 0.85f;
        }
        var start = (Node*)w.Start;
        start->V0 = 100000;
        start->Id = 0;
        return w;
    }

    /// <summary>What the predecessors' map holds for <paramref name="province"/>: its key's value, or -1 when the key is not there.</summary>
    private static int PredecessorOf(World w, int province)
    {
        var header = w.Work + 0x20;
        var buckets = *(byte**)(header + 8);
        for (var i = 0; i < *(int*)(header + 0x14) + 1 + header[0x18]; i++)
        {
            var bucket = buckets + i * 12;
            if (bucket[0] != 0 && *(int*)(bucket + 4) == province) return *(int*)(bucket + 8);
        }
        return -1;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOlderOfTwoEqualEntriesIsTheOneTheGamesHeapGivesFirst(bool flagFirst)
    {
        // From 0 the routes reach 1 with 100000 and 2 with 90000; 1 reaches 3 with 50000 in one hop and 4 with 80000;
        // 2 reaches 3 with 50000 in one hop too. After 2 is taken, its node for 3 equals 1's and stays behind 4 in
        // the game's heap; when 4 goes, the heap gives 1's node first, so the game's predecessor of 3 is 1. The
        // reference project's heap keeps one entry per province and lets the newer node replace it: there it is 2.
        (int, int, long, byte)[] routes = [(0, 1, 100000, 0), (0, 2, 90000, 0), (1, 3, 50000, 1), (1, 4, 80000, 0), (2, 3, 50000, 1)];
        var game = Manual(routes);
        using var cleanGame = game;
        var reference = Manual(routes);
        using var cleanReference = reference;
        var ours = Manual(routes);
        using var cleanOurs = ours;
        Game(game, flagFirst);
        Game(reference, flagFirst, indexed: true);
        Assert.True(ours.Search(flagFirst));
        Assert.Equal(1, PredecessorOf(game, 3));
        Assert.Equal(2, PredecessorOf(reference, 3));
        Assert.Equal(1, PredecessorOf(ours, 3));
        Same(game.Snapshot(), ours.Snapshot(), "the older of two equal entries");
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOrderIsTheGamesComparatorWithEveryBitKept(bool flagFirst)
    {
        var random = new Random(1);
        long[] values = [0, 1, -1, 5, 100000, -100000, long.MaxValue, long.MinValue, long.MaxValue - 1, long.MinValue + 1, 1L << 62, -(1L << 62), 1L << 60, 1L << 38, -(1L << 38)];
        Node Node() => new()
        {
            V0 = values[random.Next(values.Length)], V8 = values[random.Next(values.Length)], B1c = (byte)random.Next(256), B1d = (byte)random.Next(256), B1e = (byte)random.Next(256), Id = (ushort)random.Next(4),
        };
        for (var i = 0; i < 300000; i++)
        {
            var p = Node();
            var q = Node();
            SupplySearch.Order(flagFirst, p.V0, p.V8, p.B1c, p.B1d, (byte)(p.B1e & 1), p.Id, out var pA, out var pB, out var pC);
            SupplySearch.Order(flagFirst, q.V0, q.V8, q.B1c, q.B1d, (byte)(q.B1e & 1), q.Id, out var qA, out var qB, out var qC);
            Assert.Equal(GameBefore(ref p, ref q, flagFirst), SupplySearch.Before(pA, pB, pC, qA, qB, qC));
            // equal under the game's comparator exactly when the orders are equal
            var equal = !GameBefore(ref p, ref q, flagFirst) && !GameBefore(ref q, ref p, flagFirst);
            Assert.Equal(equal, pA == qA && pB == qB && pC == qC);
            SupplySearch.Values(flagFirst, pA, pB, pC, out var v0, out var v8, out var hops, out var flag);
            Assert.Equal((p.V0, p.V8, p.B1c, p.B1e & 1), (v0, v8, hops, flag));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheHeapsSiftsAreTheGamesSifts(bool flagFirst)
    {
        var random = new Random(2);
        T Pick<T>(params T[] values) => values[random.Next(values.Length)];
        var game = new List<Node>(70);
        var ours = new SupplySearch.Entry[70];
        bool First(Node a, Node b) => GameBefore(ref a, ref b, flagFirst);
        // A node and the engine's entry of one order, from values that tie often; the node's byte at 0x1F and the
        // entry's place tell equal entries apart.
        (Node Node, SupplySearch.Entry Entry) Take(int tag)
        {
            var node = new Node
            {
                V0 = Pick(-5L, 0L, 5L, 100000L, long.MinValue), V8 = Pick(0L, 7L, -7L, 100000L), B1c = (byte)Pick(0, 1, 200), B1d = (byte)Pick(0, 0x20, 0x80, 0xA0, 0xFF, 0x5F),
                B1e = (byte)Pick(0, 1, 3, 0xFE), Id = (ushort)Pick(0, 1, 2, 3, 65535), B1f = (byte)tag,
            };
            SupplySearch.Order(flagFirst, node.V0, node.V8, node.B1c, node.B1d, (byte)(node.B1e & 1), node.Id, out var a, out var b, out var c);
            return (node, new SupplySearch.Entry { A = a, B = b, C = c, Slot = (uint)tag });
        }
        for (var round = 0; round < 3000; round++)
        {
            var size = 1 + random.Next(70);
            game.Clear();
            for (var i = 0; i < size; i++)
            {
                var (node, entry) = Take(i);
                game.Add(node);
                ours[i] = entry;
            }
            // The pop's sift: the last entry to the top, then down.
            if (size > 1)
            {
                game[0] = game[size - 1];
                game.RemoveAt(size - 1);
                SiftDown(game, 0, First);
            }
            else game.Clear();
            fixed (SupplySearch.Entry* entries = ours)
            {
                if (size > 1)
                {
                    entries[0] = entries[size - 1];
                    SupplySearch.SiftDown(entries, size - 1);
                }
                for (var i = 0; i < game.Count; i++) Assert.Equal(game[i].B1f, (byte)entries[i].Slot);
                // The push's sift: the rest added again, one at a time.
                for (var i = game.Count; i < size; i++)
                {
                    var (node, entry) = Take(100 + i);
                    game.Add(node);
                    SiftUp(game, game.Count - 1, First);
                    entries[i] = entry;
                    SupplySearch.SiftUp(entries, i);
                    for (var k = 0; k < game.Count; k++) Assert.Equal(game[k].B1f, (byte)entries[k].Slot);
                }
            }
        }
    }

    [Fact]
    public void TheGameRunsItsOwnSearchWhenTheEngineCannot()
    {
        using var w = Make(3);
        var before = w.Snapshot();
        var calls = w.Calls(true);
        Assert.False(SupplySearch.Search(calls, null, w.Graph, w.System, w.Start, w.Provinces));
        Assert.False(SupplySearch.Search(calls, w.Work, null, w.System, w.Start, w.Provinces));
        Assert.False(SupplySearch.Search(calls, w.Work, w.Graph, w.System, w.Start, 0));
        Assert.False(SupplySearch.Search(calls, w.Work, w.Graph, w.System, w.Start, 65531));
        var start = (Node*)w.Start;
        var id = start->Id;
        start->Id = (ushort)w.Provinces;
        Assert.False(SupplySearch.Search(calls, w.Work, w.Graph, w.System, w.Start, w.Provinces));
        start->Id = id;
        Same(before, w.Snapshot(), "nothing written");
    }

    [Fact]
    public void TheStampsStartOverWithoutAProvinceLeftBehind()
    {
        // The stamps are 16 bit and step by four: after 16384 searches they start over and the arrays are cleared.
        using var first = Make(11);
        using var second = Make(12);
        for (var i = 0; i < 16390; i++)
        {
            var w = i % 2 == 0 ? first : second;
            Assert.True(w.Search(i % 3 == 0));
        }
        var (game, ours) = Pair(13);
        using var cleanGame = game;
        using var cleanOurs = ours;
        Game(game, true);
        Assert.True(ours.Search(true));
        Same(game.Snapshot(), ours.Snapshot(), "right after the stamps started over");
    }

    [Fact]
    public void SearchesOnSeveralThreadsKeepTheirOwnScratch()
    {
        Parallel.For(0, 48, seed =>
        {
            var (game, ours) = Pair(seed);
            using var cleanGame = game;
            using var cleanOurs = ours;
            Game(game, seed % 2 == 0);
            Assert.True(ours.Search(seed % 2 == 0));
            Same(game.Snapshot(), ours.Snapshot(), $"thread's seed {seed}");
        });
    }

    // ---- the witness ----

    /// <summary>What the game's rebuild hook keeps for a world: every province's rail map as it is.</summary>
    private static void Tracks(World w)
    {
        var buckets = *(byte**)(w.Graph + 0xF0);
        var mask = *(int*)(w.Graph + 0xFC);
        for (var i = 0; i < mask + 1 + w.Graph[0x100]; i++)
        {
            var bucket = buckets + i * Outer;
            if (bucket[4] is not 0 and not 0xFF) SupplyWitness.Recorded(*(int*)(bucket + 8), bucket + 0x10);
        }
    }

    /// <summary>The first occupied route of the world's rail graph, or null when there is none.</summary>
    private static byte* FirstRoute(World w)
    {
        var buckets = *(byte**)(w.Graph + 0xF0);
        var mask = *(int*)(w.Graph + 0xFC);
        for (var i = 0; i < mask + 1 + w.Graph[0x100]; i++)
        {
            var bucket = buckets + i * Outer;
            if (bucket[4] is 0 or 0xFF) continue;
            var edges = *(byte**)(bucket + 0x18);
            for (var e = 0; e < *(int*)(bucket + 0x24) + 1; e++)
                if (edges[e * Edge + 4] != 0) return edges + e * Edge;
        }
        return null;
    }

    private static readonly string[] Changes = ["allowance", "start", "hub", "capacity", "hops", "naval list", "zone", "system list", "rail map", "sea", "global"];

    /// <summary>What a tick changes in a world, by name: each one is applied to the engine's world and to the oracle's alike.</summary>
    private static void Change(World w, string what)
    {
        var route = FirstRoute(w);
        switch (what)
        {
            case "allowance": w.Allow[0] ^= 1; break;
            case "start": (*(long*)w.Start)--; break;
            case "hub": if (w.HubCount > 0) (*(long*)(w.Hubs + 0x10))++; break;
            case "capacity": if (route != null) (*(long*)(route + 0x80))--; break;
            case "hops": if (route != null) route[0x1C]++; break;
            case "naval list": if (w.List1Count > 0 && w.HubCount > 1) *(int*)(w.List1 + 4) = (*(int*)(w.List1 + 4) + 1) % w.HubCount; break;
            case "zone": w.Zone[0] = (short)(w.Zone[0] >= 0 ? -1 : 0); break;
            case "system list": if (*(int*)(w.System + 0x16C) > 0) (**(int**)(w.System + 0x160))++; break;
            case "rail map": if (route != null) route[4] = 0; break;
            case "sea": { var on = *(short**)(*w.SeaSlot + 0x2C0); on[0] = (short)(on[0] == 0 ? 1 : 0); break; }
            case "global": w.Globals[0] ^= 1; break;
            default: throw new ArgumentOutOfRangeException(nameof(what));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatTheReplayWritesIsWhatTheGamesSearchWrites(bool flagFirst)
    {
        for (var seed = 0; seed < 300; seed++)
        {
            SupplyWitness.Hits = SupplyWitness.Misses = 0;
            var witness = new SupplyWitness();
            // The first search of the country runs and keeps what it read; the second, over the same world, is written again.
            var first = Make(seed, roomy: true);
            using var cleanFirst = first;
            Tracks(first);
            Assert.True(first.Search(flagFirst, witness), $"seed {seed}");
            Assert.Equal(1, SupplyWitness.Misses);
            var second = Make(seed, roomy: true);
            using var cleanSecond = second;
            second.System = first.System;
            // The game has one sea distances object: both worlds read the first one's.
            second.SeaSlot = first.SeaSlot;
            Tracks(second);
            Assert.True(second.Search(flagFirst, witness), $"seed {seed}");
            Assert.True(SupplyWitness.Hits == 1, $"seed {seed}: the replay of an unchanged world missed");
            var game = Make(seed, roomy: true);
            using var cleanGame = game;
            Game(game, flagFirst);
            Same(game.Snapshot(), second.Snapshot(), $"seed {seed}, {(flagFirst ? "flag first" : "distance first")}");
            // A third search finds the maps as the replay left them, not empty: the search runs, over what is there, as the game's does.
            Assert.True(second.Search(flagFirst, witness));
            Assert.Equal(2, SupplyWitness.Misses);
            Game(game, flagFirst);
            Same(game.Snapshot(), second.Snapshot(), $"seed {seed}, the third search");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChangedInputIsTheGamesSearchAgain(bool flagFirst)
    {
        foreach (var what in Changes)
            for (var seed = 0; seed < 150; seed++)
            {
                SupplyWitness.Hits = SupplyWitness.Misses = 0;
                var witness = new SupplyWitness();
                var first = Make(seed, roomy: true);
                using var cleanFirst = first;
                Tracks(first);
                Assert.True(first.Search(flagFirst, witness));
                var second = Make(seed, roomy: true);
                using var cleanSecond = second;
                second.System = first.System;
                second.SeaSlot = first.SeaSlot;
                Tracks(second);
                Change(second, what);
                var game = Make(seed, roomy: true);
                using var cleanGame = game;
                Change(game, what);
                Assert.True(second.Search(flagFirst, witness), $"{what}, seed {seed}");
                // The first search missed; the second is a replay only where the change was nothing (a world without the thing changed).
                Assert.Equal(2, SupplyWitness.Hits + SupplyWitness.Misses);
                Game(game, flagFirst);
                Same(game.Snapshot(), second.Snapshot(), $"{what}, seed {seed}");
            }
    }

    [Fact]
    public void SeveralCountriesKeepTheirOwnWitnessOnSeveralThreads()
    {
        SupplyWitness.Hits = SupplyWitness.Misses = 0;
        var witness = new SupplyWitness();
        // The game has one rail graph: every thread's world is built from the same seed, as copies of one map are, and
        // differs in its addresses. All are made before any search, so no address is used twice.
        var worlds = Enumerable.Range(0, 48).Select(_ => (First: Make(7, roomy: true), Second: Make(7, roomy: true), Game: Make(7, roomy: true))).ToArray();
        try
        {
            Parallel.For(0, worlds.Length, i =>
            {
                var (first, second, game) = worlds[i];
                var flagFirst = i % 2 == 0;
                second.System = first.System;
                second.SeaSlot = first.SeaSlot;
                Tracks(first);
                Tracks(second);
                Assert.True(first.Search(flagFirst, witness));
                Assert.True(second.Search(flagFirst, witness));
                Game(game, flagFirst);
                Same(game.Snapshot(), second.Snapshot(), $"country {i}");
            });
        }
        finally { foreach (var (first, second, game) in worlds) { first.Dispose(); second.Dispose(); game.Dispose(); } }
        Assert.Equal(48, SupplyWitness.Hits);
    }

    [Fact]
    public void TheWitnessHooksAreInTheInstalledExe()
    {
        var image = Exe.Value;
        foreach (var pattern in new[] { Performance.Signatures.SupplyRebuildHubRail, Performance.Signatures.SupplyUpdate })
        {
            var at = image.FindAll(pattern)[0];
            Assert.True(image.InCode(at, 16));
            Assert.Equal(at, image.Function(at).Begin);
        }
    }
    [Fact]
    public void TheEngineFindsTheGameFunctionsInTheInstalledExe()
    {
        var image = Exe.Value;
        var siftByFlag = image.Function(image.FindAll(Performance.Signatures.SupplySiftByFlag)[0]).Begin;
        var siftByDistance = image.Function(image.FindAll(Performance.Signatures.SupplySiftByDistance)[0]).Begin;
        var found = new Dictionary<bool, SupplySearch.Calls>();
        foreach (var at in image.FindAll(Performance.Signatures.SupplySearch, 2))
        {
            var code = (byte*)at;
            var flagFirst = SupplySearch.CallsSift(code, siftByFlag) ? true : SupplySearch.CallsSift(code, siftByDistance) ? false : throw new InvalidOperationException("a supply search calls neither heap sift-down");
            found.Add(flagFirst, SupplySearch.Resolve(code, flagFirst));
        }
        Assert.Equal(2, found.Count);
        var flag = found[true];
        var distance = found[false];
        // Both call the same four functions and read the same six globals.
        Assert.Equal((nint)flag.HubCost, (nint)distance.HubCost);
        Assert.Equal((nint)flag.Push, (nint)distance.Push);
        Assert.Equal((nint)flag.Emplace24, (nint)distance.Emplace24);
        Assert.Equal((nint)flag.Emplace12, (nint)distance.Emplace12);
        Assert.Equal((nint)flag.SeaDistances, (nint)distance.SeaDistances);
        Assert.Equal((nint)flag.HubCostA, (nint)distance.HubCostA);
        Assert.Equal((nint)flag.HubCostB, (nint)distance.HubCostB);
        Assert.Equal((nint)flag.NavalMul, (nint)distance.NavalMul);
        Assert.Equal((nint)flag.NavalAdd, (nint)distance.NavalAdd);
        Assert.Equal((nint)flag.NavalMin, (nint)distance.NavalMin);
        foreach (var address in new[] { (nint)flag.HubCost, (nint)flag.Push, (nint)flag.Emplace24, (nint)flag.Emplace12 }) Assert.True(image.InCode(address, 8));
        foreach (var address in new[] { (nint)flag.SeaDistances, (nint)flag.HubCostA, (nint)flag.HubCostB, (nint)flag.NavalMul, (nint)flag.NavalAdd, (nint)flag.NavalMin }) Assert.True(image.InData(address, 8));
        // What the disassembly shows at their first bytes.
        Assert.Equal("48895C2410", Convert.ToHexString(new ReadOnlySpan<byte>((byte*)flag.HubCost, 5)));
        Assert.Equal("48896C2418", Convert.ToHexString(new ReadOnlySpan<byte>((byte*)flag.Push, 5)));
        Assert.Equal("48895C2410", Convert.ToHexString(new ReadOnlySpan<byte>((byte*)flag.Emplace24, 5)));
        Assert.Equal("48895C2410", Convert.ToHexString(new ReadOnlySpan<byte>((byte*)flag.Emplace12, 5)));
    }
}
