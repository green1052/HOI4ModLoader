using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

// The game's functions one search calls, by their signatures.
using unsafe HubCostFn = delegate* unmanaged<byte*, long*, long, long*>;
using unsafe PushFn = delegate* unmanaged<byte*, int*, void>;
using unsafe Emplace24Fn = delegate* unmanaged<byte*, byte*, uint, int*, long*, byte*>;
using unsafe Emplace12Fn = delegate* unmanaged<byte*, byte*, uint, int*, int*, byte*>;

namespace Performance;

/// <summary>
/// The supply search: how a country's supply spreads from a hub over the provinces by rail and by sea. The game has
/// two functions for it, the same but for the order they keep the nodes of their heap in: one puts a node's flag
/// before its distance, the other after it. Both run here. Every step is the game's own in the game's own order, so
/// the outcome is the game's to the byte: which provinces are settled and in which order, the distances and the
/// predecessors that land in the two hash maps, what is written into the reached hubs and the list of the reached
/// local hubs. The game's four functions are called where its code calls them: the hub's cost, the list's push and
/// the two maps' insertions. What is different is only the work: a node's order is three words compared as such
/// instead of seven branches over its 32 bytes; the reached provinces are told by a stamp instead of a cleared array;
/// the hubs are found through a table instead of a binary search, three times per province; the naval routes are
/// grouped by sea region once per search instead of walked whole for every hub reached. The heap stays the game's
/// binary heap, duplicates included: two entries of one province that are equal in every compared field come out in
/// the order the game's heap gives them, and that order decides the predecessor the map keeps.
/// </summary>
internal sealed unsafe partial class SupplySearch
{
    [Function(CallingConventions.Microsoft)] internal delegate void SearchFn(byte* work, byte* graph, byte* system, byte* start, int provinces);

    /// <summary>The game's code and data one search uses: four functions (the hub's cost, the list's push, the two maps' insertions), the six globals it reads, and which of the two orders it keeps.</summary>
    internal struct Calls
    {
        internal bool FlagFirst;
        internal HubCostFn HubCost;
        internal PushFn Push;
        internal Emplace24Fn Emplace24;
        internal Emplace12Fn Emplace12;
        /// <summary>The sea distances' object, read at the start of a search.</summary>
        internal byte** SeaDistances;
        /// <summary>What a hub's record and a naval route are computed with.</summary>
        internal long* HubCostA, HubCostB, NavalMul, NavalAdd, NavalMin;
    }

    private IHook<SearchFn>? _byFlag, _byDistance;
    private Calls _flag, _distance;
    private SupplyWitness? _witness;

    /// <summary>Installs the engine on both searches, keeping a witness of each with <paramref name="witness"/> when there is one. When the game's code is not as expected, both stay off.</summary>
    internal void Install(Logger log, SupplyWitness? witness)
    {
        _witness = witness;
        Part.Try(log, "the supply search's engine", () =>
        {
            var siftByFlag = Sig.Function(Sig.Find(Signatures.SupplySiftByFlag)).Begin;
            var siftByDistance = Sig.Function(Sig.Find(Signatures.SupplySiftByDistance)).Begin;
            foreach (var at in Sig.FindAll(Signatures.SupplySearch, 2))
            {
                // The two are the same down to their bytes but for the heap sift-down they call.
                var code = (byte*)at;
                if (CallsSift(code, siftByFlag))
                {
                    _flag = Resolve(code, true);
                    _byFlag = Patches.Hook<SearchFn>(at, ByFlag);
                }
                else if (CallsSift(code, siftByDistance))
                {
                    _distance = Resolve(code, false);
                    _byDistance = Patches.Hook<SearchFn>(at, ByDistance);
                }
                else throw new InvalidOperationException("a supply search does not call either heap sift-down");
            }
        });
    }

    private void ByFlag(byte* work, byte* graph, byte* system, byte* start, int provinces)
    {
        if (Search(_flag, work, graph, system, start, provinces, _witness)) return;
        _byFlag!.OriginalFunction(work, graph, system, start, provinces);
    }

    private void ByDistance(byte* work, byte* graph, byte* system, byte* start, int provinces)
    {
        if (Search(_distance, work, graph, system, start, provinces, _witness)) return;
        _byDistance!.OriginalFunction(work, graph, system, start, provinces);
    }

    /// <summary>
    /// One search in place of the game's: false when the game's own function has to run (nothing given, a start node
    /// beyond the provinces, no room for the scratch), before anything of the search's has been written. With a
    /// witness, the country's last result is written again when everything it read is as it was; otherwise the
    /// search runs and keeps what it read and wrote.
    /// </summary>
    internal static bool Search(Calls calls, byte* work, byte* graph, byte* system, byte* start, int provinces, SupplyWitness? witness = null)
    {
        if (provinces is <= 0 or > 65530 || work == null || graph == null || system == null || start == null) return false;
        if (*(ushort*)(start + 0x18) >= provinces) return false;
        var scratch = _thread ??= new Scratch();
        try { scratch.Fit(provinces, Math.Max(0, *(int*)(work + 0x2FC)) + Math.Max(0, *(int*)(work + 0x284))); }
        catch (OutOfMemoryException) { return false; }
        // The country's witness is held for the whole search; the replay comes before anything is written.
        var slot = witness?.Acquire(system);
        try
        {
            if (slot != null && slot.Replay(calls, work, graph, system, start, provinces)) return true;
            var capture = slot;
            if (capture != null)
            {
                try { if (!capture.Begin(calls, work, system, start, provinces)) capture = null; }
                catch (OutOfMemoryException) { capture = null; }
            }
            scratch.Run(calls, capture, work, graph, system, start, provinces);
            return true;
        }
        finally { if (slot != null) Interlocked.Exchange(ref slot.Busy, 0); }
    }

    /// <summary>
    /// What one search calls and reads, found in its code: each global by the instruction that reads it, each
    /// function by the call the game makes to it. Throws when one is not there.
    /// </summary>
    internal static Calls Resolve(byte* at, bool flagFirst)
    {
        const int within = 0x1500;
        byte* Global(int[] pattern, int end) { var i = Offset(at, within, pattern); return at + i + end + *(int*)(at + i + end - 4); }
        byte* Called(int[] pattern, int call) { var i = Offset(at, within, pattern); return at + i + call + 5 + *(int*)(at + i + call + 1); }
        return new Calls
        {
            FlagFirst = flagFirst,
            // mov dword ptr [r14+144h],0 (the settled count), then mov rax,[sea distances].
            SeaDistances = (byte**)Global([0x41, 0xC7, 0x86, 0x44, 0x01, 0, 0, 0, 0, 0, 0, 0x48, 0x8B, 0x05, -1, -1, -1, -1], 18),
            // imul rcx,100000h; imul rcx,[a]; ... imul rdx,[b]; mov rax,rdi: the last field of a hub's record.
            HubCostA = (long*)Global([0x48, 0x69, 0xC9, 0xA0, 0x86, 0x01, 0, 0x48, 0x0F, 0xAF, 0x0D, -1, -1, -1, -1], 15),
            HubCostB = (long*)Global([0x48, 0x0F, 0xAF, 0x15, -1, -1, -1, -1, 0x48, 0x8B, 0xC7], 8),
            // mov rcx,[rcx+50h]; mov rbx,[mul]; add rsi,rdx; mov rdi,[add]; cmovl rax,rsi; mov rcx,[min].
            NavalMul = (long*)Global([0x48, 0x8B, 0x49, 0x50, 0x48, 0x8B, 0x1D, -1, -1, -1, -1, 0x48, 0x0F, 0xAF], 11),
            NavalAdd = (long*)Global([0x48, 0x03, 0xF2, 0x48, 0x8B, 0x3D, -1, -1, -1, -1, 0x48, 0x03, 0xF7], 10),
            NavalMin = (long*)Global([0x48, 0x0F, 0x4C, 0xC6, 0x48, 0x8B, 0x0D, -1, -1, -1, -1, 0x48, 0x3B, 0xC1, 0x48, 0x0F, 0x4F, 0xC8], 11),
            // lea rdx,[rbp+0B0h]; mov rcx,r12; call: the hub's cost (system, out, province and type as one int64) -> out.
            HubCost = (HubCostFn)Called([0x48, 0x8D, 0x95, 0xB0, 0, 0, 0, 0x49, 0x8B, 0xCC, 0xE8, -1, -1, -1, -1], 10),
            // lea rcx,[r14+148h]; mov [rbp+170h],r8d; lea rdx,[rbp+170h]; call: the local hubs' list's push_back(array, value).
            Push = (PushFn)Called([0x49, 0x8D, 0x8E, 0x48, 0x01, 0, 0, 0x44, 0x89, 0x85, 0x70, 0x01, 0, 0, 0x48, 0x8D, 0x95, 0x70, 0x01, 0, 0, 0xE8, -1, -1, -1, -1], 21),
            // lea rax,[rsp+58h]; mov [rsp+20h],rax; lea r9,[rbp+170h]; lea rdx,[rbp-10h]; mov rcx,r14; call: the distances' map's TryEmplace(map, out (bucket, inserted), hash, key, value).
            Emplace24 = (Emplace24Fn)Called([0x48, 0x8D, 0x44, 0x24, 0x58, 0x48, 0x89, 0x44, 0x24, 0x20, 0x4C, 0x8D, 0x8D, 0x70, 0x01, 0, 0, 0x48, 0x8D, 0x55, 0xF0, 0x49, 0x8B, 0xCE, 0xE8, -1, -1, -1, -1], 24),
            // lea rcx,[r14+20h]; call: the predecessors' map's.
            Emplace12 = (Emplace12Fn)Called([0x49, 0x8D, 0x4E, 0x20, 0xE8, -1, -1, -1, -1], 4),
        };
    }

    /// <summary>Whether a call in the function at <paramref name="at"/> goes to <paramref name="target"/> within its first 0x400 bytes.</summary>
    internal static bool CallsSift(byte* at, nint target)
    {
        for (var i = 0; i + 5 <= 0x400; i++)
            if (at[i] == 0xE8 && (nint)(at + i + 5) + *(int*)(at + i + 1) == target) return true;
        return false;
    }

    /// <summary>The first place in the function at <paramref name="at"/> where the <paramref name="pattern"/> matches (-1: any byte); throws when there is none.</summary>
    private static int Offset(byte* at, int within, int[] pattern)
    {
        var code = new ReadOnlySpan<byte>(at, within);
        for (var i = 0; i + pattern.Length <= code.Length; i++)
        {
            var k = 0;
            while (k < pattern.Length && (pattern[k] < 0 || code[i + k] == pattern[k])) k++;
            if (k == pattern.Length) return i;
        }
        throw new InvalidOperationException($"a supply search has no {string.Join(' ', pattern.Select(p => p < 0 ? "??" : p.ToString("X2")))}");
    }

    // ---- the search itself, on the thread that asks ----

    [ThreadStatic] private static Scratch? _thread;

    private const int Hub = 0xE8, Edge = 0xA0, Outer = 0x30, Regions = 0x10000;

    /// <summary>
    /// A node's place in the order as three words, the smaller first: the flag's low bit, then in one order or the
    /// other the top bit of the second flag byte and the top bits of the distance (the greater first), then the rest
    /// of the distance, bit 5 of the flag byte (on first), the sea distance (signed, the smaller first), the hops and
    /// the province. A record adds what a node holds besides its order: the predecessor, the flag byte and the
    /// length of the path so far.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct Record
    {
        [FieldOffset(0)] internal ulong A;
        [FieldOffset(8)] internal ulong B;
        [FieldOffset(16)] internal uint C;
        [FieldOffset(20)] internal ushort Parent;
        [FieldOffset(22)] internal byte B1d;
        [FieldOffset(24)] internal long Length;
    }

    /// <summary>An entry of the heap: a node's order and the place of its record. Two entries of one province with the same order stay two entries.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct Entry
    {
        [FieldOffset(0)] internal ulong A;
        [FieldOffset(8)] internal ulong B;
        [FieldOffset(16)] internal uint C;
        [FieldOffset(20)] internal uint Slot;
    }

    private struct HubSlot { internal uint Stamp; internal int Index; internal HubSlot(uint stamp, int index) { Stamp = stamp; Index = index; } }

    /// <summary>A naval route's destination as the search reads it: its hub's capacity and cost, its row of the sea distances, the province, its zone and its sea.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct Route
    {
        [FieldOffset(0)] internal long Capacity;
        [FieldOffset(8)] internal long Cost48;
        [FieldOffset(16)] internal int Row;
        [FieldOffset(20)] internal ushort Province;
        [FieldOffset(22)] internal short Zone;
        [FieldOffset(24)] internal short Sea;
        [FieldOffset(26)] internal ushort Region;
    }

    /// <summary>What the two maps take, in the order the game gives it.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Distance { [FieldOffset(0)] internal uint Hash; [FieldOffset(4)] internal int Province; [FieldOffset(8)] internal long Value; }
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Predecessor { [FieldOffset(0)] internal uint Hash; [FieldOffset(4)] internal int Province; [FieldOffset(8)] internal int Value; }

    /// <summary>What the maps' TryEmplace hands back: the bucket it found or filled, and whether it filled it.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Emplaced { [FieldOffset(0)] internal byte* Bucket; [FieldOffset(8)] internal byte Inserted; }

    /// <summary>The game's hash of a province.</summary>
    internal static uint Hash(uint x)
    {
        x = (x ^ (x >> 16)) * 0x45D9F3Bu;
        x = (x ^ (x >> 16)) * 0x45D9F3Bu;
        return x ^ (x >> 16);
    }

    /// <summary>Whether (<paramref name="aA"/>, <paramref name="aB"/>, <paramref name="aC"/>) comes out before (<paramref name="bA"/>, <paramref name="bB"/>, <paramref name="bC"/>): the words in turn, as unsigned.</summary>
    internal static bool Before(ulong aA, ulong aB, uint aC, ulong bA, ulong bB, uint bC) => aA != bA ? aA < bA : aB != bB ? aB < bB : aC < bC;

    /// <summary>
    /// A node's order from its values, with every bit of them kept: <paramref name="flag"/> is the low bit of its byte
    /// at 0x1E and <paramref name="flags"/> its byte at 0x1D. Two nodes have the same order exactly when the game's
    /// comparator finds them equal.
    /// </summary>
    internal static void Order(bool flagFirst, long val0, long val8, byte hops, byte flags, byte flag, ushort province, out ulong a, out ulong b, out uint c)
    {
        var distance = ~(ulong)(val0 ^ long.MinValue);
        var sea = (ulong)(val8 ^ long.MinValue);
        var bit5Off = (ulong)((flags >> 5 & 1) ^ 1);
        if (flagFirst)
        {
            a = (ulong)flag << 63 | (ulong)(flags >> 7) << 62 | distance >> 2;
            b = (distance & 3) << 62 | bit5Off << 61 | sea >> 3;
        }
        else
        {
            a = (ulong)flag << 63 | distance >> 1;
            b = (distance & 1) << 63 | (ulong)(flags >> 7) << 62 | bit5Off << 61 | sea >> 3;
        }
        c = (uint)((sea & 7) << 29) | (uint)hops << 21 | province;
    }

    /// <summary>The values back from a node's order that the search goes on with: its two distances, its hops and its flag.</summary>
    internal static void Values(bool flagFirst, ulong a, ulong b, uint c, out long val0, out long val8, out byte hops, out byte flag)
    {
        var distance = flagFirst ? ((a & 0x3FFFFFFFFFFFFFFF) << 2) | (b >> 62) : ((a & 0x7FFFFFFFFFFFFFFF) << 1) | (b >> 63);
        val0 = (long)(~distance ^ 0x8000000000000000);
        var sea = ((b & 0x1FFFFFFFFFFFFFFF) << 3) | (c >> 29);
        val8 = (long)(sea ^ 0x8000000000000000);
        hops = (byte)(c >> 21);
        flag = (byte)(a >> 63);
    }

    /// <summary>
    /// The game's sift-down with the entry held aside: at every level the child that comes out first moves up over it
    /// (the right one when the two are equal), as far as the entry does not come out before that child.
    /// </summary>
    internal static void SiftDown(Entry* heap, int size)
    {
        var hole = heap[0];
        var at = 0;
        for (var left = 1; left + 1 < size; left = at * 2 + 1)
        {
            var child = Before(heap[left].A, heap[left].B, heap[left].C, heap[left + 1].A, heap[left + 1].B, heap[left + 1].C) ? left : left + 1;
            if (Before(hole.A, hole.B, hole.C, heap[child].A, heap[child].B, heap[child].C)) break;
            heap[at] = heap[child];
            at = child;
        }
        var last = at * 2 + 1;
        if (last < size && !Before(hole.A, hole.B, hole.C, heap[last].A, heap[last].B, heap[last].C))
        {
            heap[at] = heap[last];
            at = last;
        }
        heap[at] = hole;
    }

    /// <summary>The game's sift-up: the entry swaps with its parent as long as the parent does not come out before it.</summary>
    internal static void SiftUp(Entry* heap, int at)
    {
        while (at > 0)
        {
            var parent = (at - 1) / 2;
            if (Before(heap[parent].A, heap[parent].B, heap[parent].C, heap[at].A, heap[at].B, heap[at].C)) return;
            (heap[parent], heap[at]) = (heap[at], heap[parent]);
            at = parent;
        }
    }

    /// <summary>
    /// The search's memory, per thread: what is per province, the records with the heap and the offered list, and the
    /// naval routes with their grouping. Grown before a search writes anything of the game's.
    /// </summary>
    private sealed class Scratch
    {
        private int _provinces, _routes, _pool;
        private ushort _generation;
        private uint _hubGeneration, _regionGeneration;
        private ushort* _stamp;
        private int* _best;
        private HubSlot* _hub;
        private Distance* _distances;
        private Predecessor* _predecessors;
        private int* _local;
        private Record* _record;
        private Entry* _heap;
        private int* _offered;
        private Route* _route, _grouped;
        private uint* _regionStamp;
        private int* _regionCount, _regionBegin, _regionEnd;
        private ushort* _regionUsed;

        private Calls _calls;
        private ushort _bestTag, _settledTag;
        private int _records, _offeredCount, _distancesCount, _predecessorsCount, _localCount;

        /// <summary>Makes room for <paramref name="provinces"/> provinces and <paramref name="routes"/> naval routes; throws when there is none.</summary>
        internal void Fit(int provinces, int routes)
        {
            if (provinces > _provinces)
            {
                var capacity = Math.Max(provinces, _provinces * 2);
                _stamp = (ushort*)Grow(_stamp, _provinces * 2, capacity * 2);
                _best = (int*)Grow(_best, _provinces * 4, capacity * 4);
                _hub = (HubSlot*)Grow(_hub, _provinces * sizeof(HubSlot), capacity * sizeof(HubSlot));
                _distances = (Distance*)Grow(_distances, _provinces * 16, capacity * 16);
                _predecessors = (Predecessor*)Grow(_predecessors, _provinces * 16, capacity * 16);
                _local = (int*)Grow(_local, _provinces * 4, capacity * 4);
                _provinces = capacity;
            }
            if (routes > _routes)
            {
                var capacity = Math.Max(routes, _routes * 2);
                _route = (Route*)Grow(_route, 0, capacity * sizeof(Route));
                _grouped = (Route*)Grow(_grouped, 0, capacity * sizeof(Route));
                _routes = capacity;
                if (_regionStamp == null)
                {
                    _regionStamp = (uint*)Grow(null, 0, Regions * 4);
                    _regionCount = (int*)Grow(null, 0, Regions * 4);
                    _regionBegin = (int*)Grow(null, 0, Regions * 4);
                    _regionEnd = (int*)Grow(null, 0, Regions * 4);
                    _regionUsed = (ushort*)Grow(null, 0, Regions * 2);
                }
            }
            if (_pool == 0) Grow(4096);
        }

        private static void* Grow(void* block, int oldBytes, int newBytes)
        {
            var grown = NativeMemory.Realloc(block, (nuint)newBytes);
            NativeMemory.Clear((byte*)grown + oldBytes, (nuint)(newBytes - oldBytes));
            return grown;
        }

        /// <summary>Room for <paramref name="capacity"/> records: the records already there keep their content, as the heap's entries point at it.</summary>
        private void Grow(int capacity)
        {
            _record = (Record*)Grow(_record, _pool * sizeof(Record), capacity * sizeof(Record));
            _heap = (Entry*)Grow(_heap, _pool * sizeof(Entry), capacity * sizeof(Entry));
            _offered = (int*)Grow(_offered, _pool * 4, capacity * 4);
            _pool = capacity;
        }

        /// <summary>Whether the province's best node so far comes out before this one: then the game lets it be.</summary>
        private bool Kept(ushort province, ulong a, ulong b, uint c)
        {
            if (_stamp[province] != _bestTag) return false;
            var best = _record + _best[province];
            return Before(best->A, best->B, best->C, a, b, c);
        }

        /// <summary>A node that is not kept as it was takes the new one, and the province is offered to the heap after the search of this one: each offer is one more entry, whatever its order.</summary>
        private void Offer(ushort province, ulong a, ulong b, uint c, ushort parent, long length, byte flags)
        {
            if (_records == _pool) Grow(_pool * 2);
            var record = _record + _records;
            record->A = a;
            record->B = b;
            record->C = c;
            record->Parent = parent;
            record->B1d = flags;
            record->Length = length;
            _best[province] = _records++;
            _stamp[province] = _bestTag;
            _offered[_offeredCount++] = province;
        }

        /// <summary>
        /// The game's search, step for step, telling <paramref name="capture"/> what it reads. The hub records are
        /// written as they are reached, as the game writes them; the two maps and the list are given to the game's
        /// functions at the end, in the order the game gave them.
        /// </summary>
        internal void Run(Calls calls, SupplyWitness.Slot? capture, byte* work, byte* graph, byte* system, byte* start, int provinces)
        {
            _calls = calls;
            var flagFirst = calls.FlagFirst;
            var generation = unchecked((ushort)(_generation + 4));
            if (generation == 0)
            {
                NativeMemory.Clear(_stamp, (nuint)(_provinces * 2));
                generation = 4;
            }
            _generation = generation;
            _bestTag = unchecked((ushort)(generation | 1));
            _settledTag = unchecked((ushort)(generation | 3));
            var hubGeneration = _hubGeneration + 1;
            if (hubGeneration == 0)
            {
                NativeMemory.Clear(_hub, (nuint)(_provinces * sizeof(HubSlot)));
                hubGeneration = 1;
            }
            _hubGeneration = hubGeneration;
            _records = _offeredCount = _distancesCount = _predecessorsCount = _localCount = 0;

            // The hubs by their province, from the game's sorted pairs: a province that is in twice takes the first, as its search does.
            // An index below zero is no hub, as in the game's search.
            byte* hubs = *(byte**)(work + 0xB8);
            var hubCount = *(int*)(work + 0x2CC);
            var pairs = hubCount > 0 ? *(int**)(work + 0x2C0) : null;
            if (pairs != null)
                for (var i = hubCount - 1; i >= 0; i--)
                    if ((uint)pairs[2 * i] < (uint)provinces) _hub[pairs[2 * i]] = new HubSlot(hubGeneration, pairs[2 * i + 1]);

            // The start node with its flag off is the heap's first entry.
            var startId = *(ushort*)(start + 0x18);
            var first = _record;
            Order(flagFirst, *(long*)start, *(long*)(start + 8), start[0x1C], start[0x1D], 0, startId, out first->A, out first->B, out first->C);
            first->Parent = *(ushort*)(start + 0x1A);
            first->B1d = start[0x1D];
            first->Length = *(long*)(start + 0x10);
            _best[startId] = 0;
            _stamp[startId] = _bestTag;
            _heap[0] = new Entry { A = first->A, B = first->B, C = first->C, Slot = 0 };
            _records = 1;
            var size = 1;
            var settled = 0;
            var grouped = false;

            byte* allow = *(byte**)(work + 0xD0);
            short* zone = *(short**)(work + 0x230), zoneOf = *(short**)(work + 0x248);
            ushort* regionOf = *(ushort**)(work + 0x260);
            int* systemProvinces = *(int**)(system + 0x160);
            var systemCount = *(int*)(system + 0x16C);
            byte* outer = *(byte**)(graph + 0xF0);
            var outerMask = *(int*)(graph + 0xFC);
            byte* sea = *calls.SeaDistances;
            short* seaOf = sea != null ? *(short**)(sea + 0x2C0) : null;
            var seaWidth = sea != null ? *(int*)(sea + 0x2A0) : 0;
            ushort* seaMatrix = sea != null ? *(ushort**)(sea + 0x2A8) : null;
            var navalMul = *calls.NavalMul;
            var navalAdd = *calls.NavalAdd;
            var navalMin = *calls.NavalMin;

            while (size > 0)
            {
                // The heap's first comes out and the last takes its place, as in the game's heap.
                var top = _heap[0];
                size--;
                if (size > 0)
                {
                    _heap[0] = _heap[size];
                    SiftDown(_heap, size);
                }
                var u = (ushort)top.C;
                if (_stamp[u] == _settledTag) continue;
                settled++;

                // The node's values, back from its order and its record.
                var record = _record + top.Slot;
                Values(flagFirst, top.A, top.B, top.C, out var val0, out var val8, out var hops, out var flag);
                var flags = record->B1d;
                var length = record->Length;
                var parent = record->Parent;
                var hash = Hash(u);

                var slot = _hub + u;
                byte* hub = slot->Stamp == hubGeneration && slot->Index >= 0 ? hubs + Hub * slot->Index : null;
                long cost48;
                if (hub != null && *(int*)(hub + 0x80) <= 0)
                {
                    // A local hub takes this node's values; when the system's list names it, the game's list takes it too.
                    var pushed = false;
                    for (var i = 0; i < systemCount; i++)
                        if (systemProvinces[i] == u)
                        {
                            _local[_localCount++] = u;
                            pushed = true;
                            break;
                        }
                    capture?.LocalHub(slot->Index, pushed, u);
                    *(long*)(hub + 0x78) = val0;
                    *(long*)(hub + 0x18) = val0;
                    *(long*)(hub + 0x38) = *(long*)(hub + 0x40) = *(long*)(hub + 0x10) - *(long*)(hub + 0x48) + *(long*)(hub + 0x18);
                    *(long*)(hub + 0x20) = length;
                    long cost = 0;
                    cost48 = *calls.HubCost(system, &cost, *(long*)(hub + 4));
                    *(long*)(hub + 0x48) = cost48;
                    *(long*)(hub + 0x38) = *(long*)(hub + 0x40) = *(long*)(hub + 0x10) - cost48 + *(long*)(hub + 0x18);
                    *(int*)(hub + 0x90) = hops;
                    *(int*)(hub + 0x94) = flags & 0x1F;
                    *(long*)(hub + 0x88) = val8;
                    *(long*)(hub + 0x98) = unchecked(hops * 100000L * *calls.HubCostA) / 100000 + unchecked(val8 * *calls.HubCostB) / 100000;
                }
                else
                {
                    // Any other province goes into the distances' map; a hub's cost is what its routes start from.
                    cost48 = hub != null ? *(long*)(hub + 0x48) : 0;
                    _distances[_distancesCount++] = new Distance { Hash = hash, Province = u, Value = val0 };
                }
                _predecessors[_predecessorsCount++] = new Predecessor { Hash = hash, Province = u, Value = parent };
                _stamp[u] = _settledTag;
                _offeredCount = 0;

                // The hub's rail routes from this province, if the graph has it.
                byte* found = null;
                if (outer != null && outerMask >= 0)
                {
                    var bucket = outer + (outerMask & (int)hash) * Outer;
                    if (bucket[4] >= 1)
                        for (var psl = 1; ; psl++)
                        {
                            if (*(int*)(bucket + 8) == u)
                            {
                                if (bucket != outer + (outerMask + 1 + graph[0x100]) * Outer) found = bucket;
                                break;
                            }
                            bucket += Outer;
                            if (psl >= bucket[4]) break;
                        }
                }
                capture?.Rail(u, found);
                if (found != null)
                {
                    var edges = *(byte**)(found + 0x18);
                    var end = edges + (*(int*)(found + 0x24) + 1 + found[0x28]) * Edge;
                    for (var edge = edges; edge != end; edge += Edge)
                    {
                        if (edge[4] == 0) continue;
                        var v = *(ushort*)(edge + 0x92);
                        if (_stamp[v] == _settledTag) continue;
                        var required = *(int*)(edge + 0x54);
                        if (required > 0)
                        {
                            var requirements = *(int**)(edge + 0x48);
                            if (requirements == null) continue;
                            var blocked = false;
                            for (var k = 0; k < required; k++)
                                if (allow[requirements[k]] == 0)
                                {
                                    capture?.Allow(requirements[k], false);
                                    blocked = true;
                                    break;
                                }
                            if (blocked) continue;
                            for (var k = 0; k < required; k++) capture?.Allow(requirements[k], true);
                        }
                        var capacity = *(long*)(edge + 0x80);
                        var value = (val0 < capacity ? val0 : capacity) - cost48;
                        var routeHops = unchecked((byte)(hops + edge[0x1C]));
                        var routeFlags = (byte)((flags & 0x80) | (edge[0x96] & 0x1F) | (edge[0x98] != 0 || (flags & 0x20) != 0 ? 0x20 : 0) | (edge[0x99] != 0 || (flags & 0x40) != 0 ? 0x40 : 0));
                        Order(flagFirst, value, val8, routeHops, routeFlags, flag, v, out var a, out var b, out var c);
                        if (!Kept(v, a, b, c)) Offer(v, a, b, c, u, length + cost48, routeFlags);
                    }
                }

                // The naval routes from this province when its hub is a port with a zone.
                if (hub != null && *(int*)(hub + 8) == 3)
                {
                    var zoneRaw = zone[u];
                    var sourceZone = zoneRaw >= 0 ? (ushort)zoneRaw : (ushort)zoneOf[u];
                    if ((short)sourceZone >= 0)
                    {
                        capture?.Naval(u, (byte*)zone, (byte*)zoneOf, (byte*)regionOf);
                        var sourceCapacity = unchecked(*(long*)(hub + 0x50) * navalMul) / 100000 + navalAdd;
                        var sourceFlag = flag != 0 || zoneRaw < 0;
                        if (!grouped)
                        {
                            grouped = true;
                            Group(hubs, provinces, work, zone, zoneOf, regionOf, seaOf, seaWidth, navalMul, navalAdd);
                        }
                        var sourceRegion = regionOf[sourceZone];
                        if (_regionStamp[sourceRegion] == _regionGeneration)
                        {
                            var sourceSea = seaOf != null ? seaOf[u] : (short)-1;
                            var sourceRow = sourceSea >= 0 ? unchecked(sourceSea * seaWidth - ((sourceSea * (sourceSea - 1)) >> 1) - sourceSea) : 0;
                            for (var i = _regionBegin[sourceRegion]; i < _regionEnd[sourceRegion]; i++)
                            {
                                var route = _grouped + i;
                                var v = route->Province;
                                if (_stamp[v] == _settledTag) continue;
                                var capacity = sourceCapacity < route->Capacity ? sourceCapacity : route->Capacity;
                                if (capacity < navalMin) capacity = navalMin;
                                var value = (val0 < capacity ? val0 : capacity) - route->Cost48;
                                var routeFlags = (byte)(flags | 0x80);
                                var routeFlag = sourceFlag || route->Zone < 0 || route->Zone != zoneRaw ? 1u : 0u;
                                Order(flagFirst, value, val8, hops, routeFlags, (byte)routeFlag, v, out var a, out var b, out var c);
                                if (Kept(v, a, b, c)) continue;
                                // The sea between the two ports adds to the node's sea distance, and it is compared again.
                                var seaDistance = 0;
                                var targetSea = route->Sea;
                                if (seaOf != null)
                                {
                                    if (sourceSea < 0 || targetSea < 0) seaDistance = 0xFFFF;
                                    else if (seaMatrix != null)
                                        seaDistance = sourceSea <= targetSea ? seaMatrix[sourceRow + targetSea] : seaMatrix[route->Row + sourceSea];
                                }
                                if (seaDistance != 0)
                                {
                                    Order(flagFirst, value, val8 + seaDistance * 100000L, hops, routeFlags, (byte)routeFlag, v, out a, out b, out c);
                                    if (Kept(v, a, b, c)) continue;
                                }
                                Offer(v, a, b, c, u, length + route->Cost48, routeFlags);
                            }
                        }
                    }
                }

                // Every province offered goes into the heap with its best node, in the order it was offered.
                for (var i = 0; i < _offeredCount; i++)
                {
                    var best = _record + _best[_offered[i]];
                    _heap[size] = new Entry { A = best->A, B = best->B, C = best->C, Slot = (uint)_best[_offered[i]] };
                    SiftUp(_heap, size);
                    size++;
                }
            }

            // What the game's own code writes through its functions, in its order.
            *(int*)(work + 0x154) = 0;
            for (var i = 0; i < _localCount; i++)
            {
                var province = _local[i];
                calls.Push(work + 0x148, &province);
            }
            for (var i = 0; i < _distancesCount; i++)
            {
                var distance = _distances[i];
                var province = distance.Province;
                var value = distance.Value;
                var emplaced = new Emplaced();
                calls.Emplace24(work, (byte*)&emplaced, distance.Hash, &province, &value);
                if (emplaced.Inserted == 0) *(long*)(emplaced.Bucket + 0x10) = value;
            }
            for (var i = 0; i < _predecessorsCount; i++)
            {
                var predecessor = _predecessors[i];
                var province = predecessor.Province;
                var value = predecessor.Value;
                var emplaced = new Emplaced();
                calls.Emplace12(work + 0x20, (byte*)&emplaced, predecessor.Hash, &province, &value);
            }
            *(int*)(work + 0x144) = settled;
            capture?.Commit(work);
        }

        /// <summary>
        /// The naval routes of both lists that can still be reached, grouped by their sea region in the lists' order;
        /// a settled province or one without a zone is left out, as the game's walk leaves it out.
        /// </summary>
        private void Group(byte* hubs, int provinces, byte* work, short* zone, short* zoneOf, ushort* regionOf, short* seaOf, int seaWidth, long navalMul, long navalAdd)
        {
            var generation = _regionGeneration + 1;
            if (generation == 0)
            {
                NativeMemory.Clear(_regionStamp, (nuint)Regions * 4);
                generation = 1;
            }
            _regionGeneration = generation;
            var count = 0;
            var used = 0;
            void Take(int index)
            {
                var hub = hubs + Hub * index;
                var province = *(int*)(hub + 4);
                if ((uint)province >= (uint)provinces || _stamp[province] == _settledTag) return;
                var raw = zone[province];
                var target = raw >= 0 ? raw : zoneOf[province];
                if (target < 0) return;
                var region = regionOf[target];
                var seaIndex = seaOf != null ? seaOf[province] : (short)-1;
                _route[count++] = new Route
                {
                    Capacity = unchecked(*(long*)(hub + 0x50) * navalMul) / 100000 + navalAdd,
                    Cost48 = *(long*)(hub + 0x48),
                    Row = seaIndex >= 0 ? unchecked(seaIndex * seaWidth - ((seaIndex * (seaIndex - 1)) >> 1) - seaIndex) : 0,
                    Province = (ushort)province,
                    Zone = raw,
                    Sea = seaIndex,
                    Region = region,
                };
                if (_regionStamp[region] != generation)
                {
                    _regionStamp[region] = generation;
                    _regionCount[region] = 1;
                    _regionUsed[used++] = (ushort)region;
                }
                else _regionCount[region]++;
            }
            // The first list holds (tag, hub) pairs, the second hubs alone.
            var first = *(byte**)(work + 0x2F0);
            if (first != null)
                for (var i = 0; i < *(int*)(work + 0x2FC); i++) Take(*(int*)(first + 8 * i + 4));
            var second = *(byte**)(work + 0x278);
            if (second != null)
                for (var i = 0; i < *(int*)(work + 0x284); i++) Take(*(int*)(second + 4 * i));
            var cursor = 0;
            for (var i = 0; i < used; i++)
            {
                var region = _regionUsed[i];
                _regionBegin[region] = _regionEnd[region] = cursor;
                cursor += _regionCount[region];
            }
            for (var i = 0; i < count; i++)
            {
                var route = _route[i];
                _grouped[_regionEnd[route.Region]++] = route;
            }
        }
    }
}
