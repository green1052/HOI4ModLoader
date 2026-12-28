using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A country's supply search, written again instead of run when everything the last one read is as it was. The
/// engine keeps, for one search of a country, what it read and what it wrote; the next search of the same country
/// with the same start node checks every one of those reads against the game's memory as it is now (the hubs and
/// their costs, the rail maps' content, the requirements' allowances, the ports' zones, the sea distances, the five
/// globals) and, when all are equal, writes what it wrote then: the reached hubs' records, the two hash maps' slots
/// and the list of the local hubs, which is what the game's search writes. A read that differs, a map that does not
/// start empty with the room it had, or a search that changed any map while it ran, is the game's own search again,
/// so a replay is never anything but the game's result. Two hooks feed it: a province's rail map is hashed when the
/// game makes it over (that is the only writer of these maps), and a full supply update, or a different supply
/// system, counts as a reset, after which nothing is replayed before a new search was captured.
/// </summary>
internal sealed unsafe class SupplyWitness
{
    [Function(CallingConventions.Microsoft)] internal delegate void RebuildFn(int province, byte* innerMap);
    [Function(CallingConventions.Microsoft)] internal delegate void UpdateFn(byte* system, byte incremental);

    private const int Provinces = 0x10000, Slots = 1024, Edge = 0xA0, Hub = 0xE8, Outer = 0x30;
    private const ulong Golden = 0x9E3779B97F4A7C15;

    /// <summary>What the game's last rebuild of one province's rail map left in it.</summary>
    internal struct Track { internal ulong H1, H2; internal uint Occupied; }

    internal struct HubInput { internal int Index, Province, Type, Local; internal long Base10, Old48, Capacity; }
    internal struct NavalInput { internal int Index, Province; internal long Capacity, Old48; }
    internal struct Port { internal int Province; internal short Zone, ZoneOf; internal ushort Region; }
    internal struct Rail { internal int Province; internal Track Track; }
    internal struct Reached { internal int Index, Pushed; }
    internal struct HubOutput { internal int Index, Pushed, Province, Type, F90, F94; internal long F18, F20, F38, F40, F48, F78, F88, F98; }
    internal struct Rh24 { internal int Slot; internal uint Hash; internal byte Psl; internal int Key; internal long Value; }
    internal struct Rh12 { internal int Slot; internal byte Psl; internal int Key, Value; }

    private static Track[]? _tracks;
    private static int _rebuilding, _railSerial, _resets;
    private static nint _lastSystem;
    internal static int Hits, Misses;

    private readonly Slot?[] _slots = new Slot?[Slots];
    private IHook<RebuildFn>? _rebuild;
    private IHook<UpdateFn>? _update;

    /// <summary>Installs the two hooks the witness is fed through; without the first one there is no witness.</summary>
    internal void Install(Logger log)
    {
        _tracks ??= new Track[Provinces];
        Part.Try(log, "the supply search's witness: the rail maps' rebuilds", () => _rebuild = Patches.Hook<RebuildFn>(Sig.Find(Signatures.SupplyRebuildHubRail), Rebuilt));
        if (_rebuild == null) return;
        Part.Try(log, "the supply search's witness: the supply's update", () => _update = Patches.Hook<UpdateFn>(Sig.Find(Signatures.SupplyUpdate), Updated));
    }

    private void Rebuilt(int province, byte* innerMap)
    {
        Interlocked.Increment(ref _rebuilding);
        Interlocked.Increment(ref _railSerial);
        _rebuild!.OriginalFunction(province, innerMap);
        Recorded(province, innerMap);
        Interlocked.Decrement(ref _rebuilding);
    }

    /// <summary>Keeps what a province's rail map holds after the game made it over, as its search reads it.</summary>
    internal static void Recorded(int province, byte* innerMap) => (_tracks ??= new Track[Provinces])[province] = Digest(innerMap);

    private void Updated(byte* system, byte incremental)
    {
        var previous = Interlocked.Exchange(ref _lastSystem, (nint)system);
        if (incremental == 0 || (previous != 0 && previous != (nint)system)) Interlocked.Increment(ref _resets);
        _update!.OriginalFunction(system, incremental);
    }

    /// <summary>
    /// One province's rail map as the search reads it, mixed into two words with its routes counted: each route's
    /// province, capacity, hops, its five low flag bits, its two flag bytes and the provinces it needs, in the order
    /// the search walks them.
    /// </summary>
    internal static Track Digest(byte* innerMap)
    {
        var track = default(Track);
        if (innerMap == null) return track;
        var edges = *(byte**)(innerMap + 8);
        var count = *(int*)(innerMap + 0x10);
        var mask = *(int*)(innerMap + 0x14);
        if (edges == null || count <= 0 || mask < 0) return track;
        var end = edges + (mask + 1 + innerMap[0x18]) * Edge;
        ulong h1 = 0x243F6A8885A308D3, h2 = 0x13198A2E03707344;
        uint occupied = 0;
        for (var edge = edges; edge != end; edge += Edge)
        {
            if (edge[4] == 0) continue;
            occupied++;
            var required = *(int*)(edge + 0x54);
            var meta = (ulong)*(ushort*)(edge + 0x92) | (ulong)edge[0x1C] << 16 | (ulong)(edge[0x96] & 0x1F) << 24
                | (edge[0x98] != 0 ? 1ul << 30 : 0) | (edge[0x99] != 0 ? 1ul << 31 : 0) | (ulong)(uint)required << 32;
            var capacity = *(ulong*)(edge + 0x80);
            h1 = Mix(h1, meta);
            h1 = Mix(h1, capacity);
            h2 = Mix(h2, capacity ^ (meta * Golden));
            if (required <= 0 || *(int**)(edge + 0x48) == null) continue;
            var needs = *(int**)(edge + 0x48);
            for (var k = 0; k < required; k++)
            {
                h1 = Mix(h1, (uint)needs[k]);
                h2 = Mix(h2, (uint)needs[k] ^ (ulong)k);
            }
        }
        return new Track { H1 = h1, H2 = h2, Occupied = occupied };
    }

    private static ulong Mix(ulong h, ulong v)
    {
        v ^= v >> 30;
        v *= 0xBF58476D1CE4E5B9;
        v ^= v >> 27;
        v *= 0x94D049BB133111EB;
        return h ^ (v + 0x9E3779B97F4A7C15 + (h << 6) + (h >> 2));
    }

    /// <summary>The game's lookup of a province in the rail graph: its outer bucket, or null.</summary>
    internal static byte* Lookup(byte* graph, int province)
    {
        var buckets = *(byte**)(graph + 0xF0);
        var mask = *(int*)(graph + 0xFC);
        if (buckets == null || mask < 0) return null;
        var end = buckets + (mask + 1 + graph[0x100]) * Outer;
        var bucket = buckets + (mask & (int)SupplySearch.Hash((uint)province)) * Outer;
        if (bucket[4] < 1) return null;
        for (var psl = 1; ; psl++)
        {
            if (*(int*)(bucket + 8) == province) return bucket != end ? bucket : null;
            bucket += Outer;
            if (psl >= bucket[4]) return null;
        }
    }

    /// <summary>The sea object as the search reads it: which sea each province lies on, and the distances between the seas.</summary>
    internal static ulong Sea(byte* sea, int provinces)
    {
        if (sea == null) return 0;
        ulong hash = 0x9E3779B97F4A7C15;
        var on = *(short**)(sea + 0x2C0);
        var width = *(int*)(sea + 0x2A0);
        var matrix = *(ushort**)(sea + 0x2A8);
        if (on != null)
            for (var i = 0; i < provinces; i++) hash = Mix(hash, (ulong)(ushort)on[i]);
        if (matrix != null && width >= 2)
        {
            var count = (width - 1) * width - (width - 2) * (width - 1) / 2;
            for (var i = 0; i < count; i++) hash = Mix(hash, matrix[i]);
        }
        return hash;
    }

    /// <summary>The one country's witness, held for one search; null when another search holds it.</summary>
    internal Slot? Acquire(byte* system)
    {
        if (system == null) return null;
        var at = (int)((ulong)system * Golden >> 54) & (Slots - 1);
        for (var i = 0; i < Slots; i++)
        {
            var slot = Volatile.Read(ref _slots[at]);
            if (slot == null)
            {
                slot = new Slot { System = system };
                if (Interlocked.CompareExchange(ref _slots[at], slot, null) != null) continue;
            }
            else if (slot.System != system && i < Slots - 1)
            {
                at = (at + 1) & (Slots - 1);
                continue;
            }
            if (Interlocked.CompareExchange(ref slot.Busy, 1, 0) != 0) return null;
            // The table is full: the place of the hash is made over for this country.
            if (slot.System != system)
            {
                slot.System = system;
                slot.Valid = false;
            }
            return slot;
        }
        return null;
    }

    /// <summary>
    /// One country's witness: what a search read and what it wrote. It is written while the search runs and is
    /// valid only once the search is over and nothing changed while it ran.
    /// </summary>
    internal sealed unsafe class Slot
    {
        internal byte* System;
        internal int Busy;
        internal bool Valid, FlagFirst, AnyNaval;
        internal int Provinces, Resets, RailSerial, SettledCount;
        internal long HubA, HubB, NavalMul, NavalAdd, NavalMin;
        internal byte* Sea;
        internal ulong SeaHash;
        internal int Rh24Mask, Rh24Size, Rh12Mask, Rh12Size;
        internal byte Rh24Max, Rh12Max;

        internal readonly byte[] Start = new byte[32];
        internal int[] SystemList = [], HubMap = [], Naval1 = [], Naval2 = [], RailAbsent = [], Zero = [], Nonzero = [], Marks = [], PortMarks = [], HubMarks = [];
        internal HubInput[] HubInputs = [];
        internal NavalInput[] NavalInputs = [];
        internal Port[] Ports = [];
        internal Rail[] Rails = [];
        internal Reached[] Locals = [];
        internal HubOutput[] HubOutputs = [];
        internal Rh24[] Rh24s = [];
        internal Rh12[] Rh12s = [];
        internal int HubInputCount, NavalInputCount, PortCount, RailCount, RailAbsentCount, ZeroCount, NonzeroCount, LocalCount, HubOutputCount, Rh24Count, Rh12Count;

        /// <summary>
        /// The search's fixed inputs, before it runs: false when the witness cannot be kept (a map that is not empty
        /// with nothing left in it, which a replay needs, or a list that is not there).
        /// </summary>
        internal bool Begin(SupplySearch.Calls calls, byte* work, byte* system, byte* start, int provinces)
        {
            Valid = false;
            var buckets24 = *(byte**)(work + 8);
            var buckets12 = *(byte**)(work + 0x28);
            if (buckets24 == null || buckets12 == null || !Empty(buckets24, Rh24Mask = *(int*)(work + 0x14), Rh24Max = work[0x18], 24, 4) || !Empty(buckets12, Rh12Mask = *(int*)(work + 0x34), Rh12Max = work[0x38], 12, 0)) return false;

            var hubCount = *(int*)(work + 0x2CC);
            var systemCount = *(int*)(system + 0x16C);
            var nc1 = *(int*)(work + 0x2FC);
            var nc2 = *(int*)(work + 0x284);
            if (hubCount < 0 || systemCount < 0 || nc1 < 0 || nc2 < 0) return false;
            var hmap = *(int**)(work + 0x2C0);
            var hubs = *(byte**)(work + 0xB8);
            var total = *(int*)(work + 0xC4);
            if (hubCount > 0 && (hmap == null || hubs == null || total <= 0)) return false;
            if (systemCount > 0 && *(int**)(system + 0x160) == null) return false;
            if (nc1 + nc2 > 0 && (hubs == null || total <= 0 || (nc1 > 0 && *(byte**)(work + 0x2F0) == null) || (nc2 > 0 && *(byte**)(work + 0x278) == null))) return false;

            FlagFirst = calls.FlagFirst;
            Provinces = provinces;
            Resets = Volatile.Read(ref _resets);
            RailSerial = Volatile.Read(ref _railSerial);
            HubA = *calls.HubCostA;
            HubB = *calls.HubCostB;
            NavalMul = *calls.NavalMul;
            NavalAdd = *calls.NavalAdd;
            NavalMin = *calls.NavalMin;
            Sea = *calls.SeaDistances;
            fixed (byte* copy = Start)
            {
                Buffer.MemoryCopy(start, copy, 32, 32);
                copy[0x1E] = 0;
                copy[0x1F] = 0;
            }
            Copy(ref SystemList, systemCount, (byte*)*(int**)(system + 0x160), 4);
            Copy(ref HubMap, 2 * hubCount, (byte*)hmap, 4);
            HubInputCount = 0;
            if (hubCount > 0)
            {
                HubInputs = Fit(HubInputs, hubCount);
                HubMarks = Fit(HubMarks, total);
                Array.Clear(HubMarks);
                for (var i = 0; i < hubCount; i++)
                {
                    // An index beyond the hubs is no hub, as in the game's search: nothing of it is read.
                    var index = hmap[2 * i + 1];
                    if ((uint)index >= (uint)total) continue;
                    var h = hubs + index * Hub;
                    HubInputs[HubInputCount++] = new HubInput
                    {
                        Index = index, Province = *(int*)(h + 4), Type = *(int*)(h + 8), Local = *(int*)(h + 0x80) <= 0 ? 1 : 0,
                        Base10 = *(long*)(h + 0x10), Old48 = *(long*)(h + 0x48), Capacity = *(int*)(h + 8) == 3 ? *(long*)(h + 0x50) : 0,
                    };
                }
            }
            var naval = nc1 + nc2;
            Copy(ref Naval1, 2 * nc1, *(byte**)(work + 0x2F0), 4);
            Copy(ref Naval2, nc2, *(byte**)(work + 0x278), 4);
            NavalInputCount = 0;
            if (naval > 0)
            {
                NavalInputs = Fit(NavalInputs, naval);
                Array.Clear(HubMarks);
                void Take(int index)
                {
                    if ((uint)index >= (uint)total || HubMarks[index] != 0) return;
                    HubMarks[index] = 1;
                    var h = hubs + index * Hub;
                    NavalInputs[NavalInputCount++] = new NavalInput { Index = index, Province = *(int*)(h + 4), Capacity = *(long*)(h + 0x50), Old48 = *(long*)(h + 0x48) };
                }
                for (var i = 0; i < nc1; i++) Take(Naval1[2 * i + 1]);
                for (var i = 0; i < nc2; i++) Take(Naval2[i]);
            }
            Marks = Fit(Marks, provinces);
            Array.Clear(Marks);
            PortMarks = Fit(PortMarks, provinces);
            Array.Clear(PortMarks);
            PortCount = RailCount = RailAbsentCount = ZeroCount = NonzeroCount = LocalCount = 0;
            AnyNaval = false;
            return true;
        }

        /// <summary>Whether every slot of a map is empty.</summary>
        private static bool Empty(byte* buckets, int mask, int maxPsl, int size, int pslAt)
        {
            if (mask < 0) return false;
            for (var at = buckets; at < buckets + ((long)mask + 1 + maxPsl) * size; at += size)
                if (at[pslAt] != 0) return false;
            return true;
        }

        /// <summary>The array with room for <paramref name="count"/> elements, grown to twice its length at least; what it holds stays.</summary>
        private static T[] Fit<T>(T[] array, int count)
        {
            if (array.Length >= count) return array;
            var grown = new T[Math.Max(count, array.Length * 2)];
            Array.Copy(array, grown, array.Length);
            return grown;
        }

        /// <summary>Copies <paramref name="count"/> ints from the game's memory into <paramref name="array"/>, grown to hold them.</summary>
        private static void Copy(ref int[] array, int count, byte* from, int bytesEach)
        {
            if (count == 0) return;
            array = Fit(array, count);
            fixed (int* to = array) Buffer.MemoryCopy(from, to, count * bytesEach, count * bytesEach);
        }

        /// <summary>A local hub reached: its record's place, and whether the system's list took the province.</summary>
        internal void LocalHub(int index, bool pushed, int province)
        {
            Locals = Fit(Locals, LocalCount + 1);
            Locals[LocalCount++] = new Reached { Index = index, Pushed = pushed ? province : -1 };
        }

        /// <summary>A province looked up in the rail graph: its map's content as the game last made it, or that there is none.</summary>
        internal void Rail(int province, byte* bucket)
        {
            if (bucket != null)
            {
                Rails = Fit(Rails, RailCount + 1);
                Rails[RailCount++] = new Rail { Province = province, Track = _tracks![province] };
            }
            else
            {
                RailAbsent = Fit(RailAbsent, RailAbsentCount + 1);
                RailAbsent[RailAbsentCount++] = province;
            }
        }

        /// <summary>A province a route needs, and whether the country may pass through it.</summary>
        internal void Allow(int province, bool passed)
        {
            if ((uint)province >= (uint)Provinces || province >= Marks.Length || Marks[province] != 0) return;
            Marks[province] = 1;
            if (passed)
            {
                Nonzero = Fit(Nonzero, NonzeroCount + 1);
                Nonzero[NonzeroCount++] = province;
            }
            else
            {
                Zero = Fit(Zero, ZeroCount + 1);
                Zero[ZeroCount++] = province;
            }
        }

        /// <summary>A port with a zone reached, from which the naval routes were walked.</summary>
        internal void Naval(int province, byte* zone, byte* zoneOf, byte* regionOf)
        {
            AnyNaval = true;
            Port(province, zone, zoneOf, regionOf);
        }

        private void Port(int province, byte* zone, byte* zoneOf, byte* regionOf)
        {
            if ((uint)province >= (uint)PortMarks.Length || PortMarks[province] != 0) return;
            PortMarks[province] = 1;
            var raw = *(short*)(zone + 2 * province);
            var z = raw >= 0 ? raw : *(short*)(zoneOf + 2 * province);
            Ports = Fit(Ports, PortCount + 1);
            Ports[PortCount++] = new Port { Province = province, Zone = raw, ZoneOf = *(short*)(zoneOf + 2 * province), Region = z >= 0 ? *(ushort*)(regionOf + 2 * z) : (ushort)0 };
        }

        /// <summary>
        /// Keeps what the search wrote, once it is over: nothing is kept when a rail map was made over or the supply was
        /// reset while the search ran, or when one of the maps grew (a replay needs the room the search started with).
        /// </summary>
        internal void Commit(byte* work)
        {
            Valid = false;
            if (Volatile.Read(ref _resets) != Resets || Volatile.Read(ref _railSerial) != RailSerial || Volatile.Read(ref _rebuilding) != 0) return;
            var hubs = *(byte**)(work + 0xB8);
            SettledCount = *(int*)(work + 0x144);
            HubOutputCount = 0;
            if (LocalCount > 0)
            {
                if (hubs == null) return;
                HubOutputs = Fit(HubOutputs, LocalCount);
                for (var i = 0; i < LocalCount; i++)
                {
                    var h = hubs + Locals[i].Index * Hub;
                    HubOutputs[HubOutputCount++] = new HubOutput
                    {
                        Index = Locals[i].Index, Pushed = Locals[i].Pushed, Province = *(int*)(h + 4), Type = *(int*)(h + 8),
                        F18 = *(long*)(h + 0x18), F20 = *(long*)(h + 0x20), F38 = *(long*)(h + 0x38), F40 = *(long*)(h + 0x40), F48 = *(long*)(h + 0x48),
                        F78 = *(long*)(h + 0x78), F88 = *(long*)(h + 0x88), F90 = *(int*)(h + 0x90), F94 = *(int*)(h + 0x94), F98 = *(long*)(h + 0x98),
                    };
                }
            }
            if (AnyNaval)
            {
                var zone = *(short**)(work + 0x230);
                var zoneOf = *(short**)(work + 0x248);
                var regionOf = *(ushort**)(work + 0x260);
                if (zone == null || zoneOf == null || regionOf == null) return;
                for (var i = 0; i < NavalInputCount; i++) Port(NavalInputs[i].Province, (byte*)zone, (byte*)zoneOf, (byte*)regionOf);
                SeaHash = SupplyWitness.Sea(Sea, Provinces);
            }
            var size24 = *(int*)(work + 0x10);
            var max24 = work[0x18];
            var size12 = *(int*)(work + 0x30);
            var max12 = work[0x38];
            if (*(int*)(work + 0x14) != Rh24Mask || max24 != Rh24Max || *(int*)(work + 0x34) != Rh12Mask || max12 != Rh12Max) return;
            Rh24Size = size24;
            Rh12Size = size12;
            var buckets24 = *(byte**)(work + 8);
            var buckets12 = *(byte**)(work + 0x28);
            Rh24s = Fit(Rh24s, size24);
            Rh12s = Fit(Rh12s, size12);
            Rh24Count = 0;
            for (var i = 0; i < Rh24Mask + 1 + max24; i++)
            {
                var b = buckets24 + i * 24;
                if (b[4] == 0) continue;
                if (Rh24Count == Rh24s.Length) return;
                Rh24s[Rh24Count++] = new Rh24 { Slot = i, Hash = *(uint*)b, Psl = b[4], Key = *(int*)(b + 8), Value = *(long*)(b + 0x10) };
            }
            Rh12Count = 0;
            for (var i = 0; i < Rh12Mask + 1 + max12; i++)
            {
                var b = buckets12 + i * 12;
                if (b[0] == 0) continue;
                if (Rh12Count == Rh12s.Length) return;
                Rh12s[Rh12Count++] = new Rh12 { Slot = i, Psl = b[0], Key = *(int*)(b + 4), Value = *(int*)(b + 8) };
            }
            if (Rh24Count != size24 || Rh12Count != size12) return;
            Valid = true;
        }

        /// <summary>
        /// Writes the kept result in place of the search when every input the search read is as it was; false when one
        /// is not, and the search runs.
        /// </summary>
        internal bool Replay(SupplySearch.Calls calls, byte* work, byte* graph, byte* system, byte* start, int provinces)
        {
            if (!Valid || FlagFirst != calls.FlagFirst || Provinces != provinces || Volatile.Read(ref _resets) != Resets) return Miss();
            if (HubA != *calls.HubCostA || HubB != *calls.HubCostB || NavalMul != *calls.NavalMul || NavalAdd != *calls.NavalAdd || NavalMin != *calls.NavalMin || Sea != *calls.SeaDistances) return Miss();
            var same = true;
            fixed (byte* copy = Start)
                for (var i = 0; i < 0x1E && same; i++) same = start[i] == copy[i];
            // The start node's byte at 0x1E counts as its low bit only, which the search clears; the one at 0x1F is never read.
            if (!same) return Miss();
            // The maps as the search started with them: empty, with the room they had, and nothing left in them.
            var buckets24 = *(byte**)(work + 8);
            var buckets12 = *(byte**)(work + 0x28);
            if (*(int*)(work + 0x10) != 0 || *(int*)(work + 0x30) != 0 || buckets24 == null || buckets12 == null) return Miss();
            if (*(int*)(work + 0x14) != Rh24Mask || work[0x18] != Rh24Max || *(int*)(work + 0x34) != Rh12Mask || work[0x38] != Rh12Max) return Miss();
            if (!Empty(buckets24, Rh24Mask, Rh24Max, 24, 4) || !Empty(buckets12, Rh12Mask, Rh12Max, 12, 0)) return Miss();

            var systemCount = *(int*)(system + 0x16C);
            if (systemCount != SystemList.Length) return Miss();
            fixed (int* list = SystemList)
                if (systemCount > 0 && !Same((byte*)*(int**)(system + 0x160), (byte*)list, systemCount * 4)) return Miss();
            var hubs = *(byte**)(work + 0xB8);
            var total = *(int*)(work + 0xC4);
            var hubCount = HubMap.Length / 2;
            if (*(int*)(work + 0x2CC) != hubCount) return Miss();
            fixed (int* map = HubMap)
                if (hubCount > 0 && (hubs == null || !Same((byte*)*(int**)(work + 0x2C0), (byte*)map, hubCount * 8))) return Miss();
            for (var i = 0; i < HubInputCount; i++)
            {
                var input = HubInputs[i];
                if ((uint)input.Index >= (uint)total) return Miss();
                var h = hubs + input.Index * Hub;
                if (*(int*)(h + 4) != input.Province || *(int*)(h + 8) != input.Type || (*(int*)(h + 0x80) <= 0) != (input.Local != 0) || *(long*)(h + 0x10) != input.Base10 || *(long*)(h + 0x48) != input.Old48) return Miss();
                if (input.Type == 3 && *(long*)(h + 0x50) != input.Capacity) return Miss();
            }
            for (var i = 0; i < HubOutputCount; i++)
            {
                long cost = 0;
                if (*calls.HubCost(system, &cost, *(long*)(hubs + HubOutputs[i].Index * Hub + 4)) != HubOutputs[i].F48) return Miss();
            }
            if (AnyNaval)
            {
                var nc1 = Naval1.Length / 2;
                var nc2 = Naval2.Length;
                if (*(int*)(work + 0x2FC) != nc1 || *(int*)(work + 0x284) != nc2 || Sea == null || SupplyWitness.Sea(Sea, provinces) != SeaHash) return Miss();
                fixed (int* one = Naval1, two = Naval2)
                    if (!Same(*(byte**)(work + 0x2F0), (byte*)one, nc1 * 8) || !Same(*(byte**)(work + 0x278), (byte*)two, nc2 * 4)) return Miss();
                for (var i = 0; i < NavalInputCount; i++)
                {
                    var input = NavalInputs[i];
                    if ((uint)input.Index >= (uint)total) return Miss();
                    var h = hubs + input.Index * Hub;
                    if (*(int*)(h + 4) != input.Province || *(long*)(h + 0x50) != input.Capacity || *(long*)(h + 0x48) != input.Old48) return Miss();
                }
                var zone = *(short**)(work + 0x230);
                var zoneOf = *(short**)(work + 0x248);
                var regionOf = *(ushort**)(work + 0x260);
                if (zone == null || zoneOf == null || regionOf == null) return Miss();
                for (var i = 0; i < PortCount; i++)
                {
                    var port = Ports[i];
                    var raw = zone[port.Province];
                    var z = raw >= 0 ? raw : zoneOf[port.Province];
                    if (raw != port.Zone || zoneOf[port.Province] != port.ZoneOf || z >= 0 && regionOf[z] != port.Region) return Miss();
                }
            }
            for (var i = 0; i < RailCount; i++)
            {
                var bucket = SupplyWitness.Lookup(graph, Rails[i].Province);
                // The inner map is the value of the outer bucket, which starts at its 0x10.
                if (bucket == null) return Miss();
                var track = SupplyWitness.Digest(bucket + 0x10);
                if (track.H1 != Rails[i].Track.H1 || track.H2 != Rails[i].Track.H2 || track.Occupied != Rails[i].Track.Occupied) return Miss();
            }
            for (var i = 0; i < RailAbsentCount; i++)
                if (SupplyWitness.Lookup(graph, RailAbsent[i]) != null) return Miss();
            var allow = *(byte**)(work + 0xD0);
            if (ZeroCount + NonzeroCount > 0 && allow == null) return Miss();
            for (var i = 0; i < ZeroCount; i++)
                if (allow[Zero[i]] != 0) return Miss();
            for (var i = 0; i < NonzeroCount; i++)
                if (allow[Nonzero[i]] == 0) return Miss();

            // Everything is as it was: what the search wrote is written again.
            Interlocked.Increment(ref Hits);
            for (var i = 0; i < Rh24Count; i++)
            {
                var r = Rh24s[i];
                var b = buckets24 + r.Slot * 24;
                *(uint*)b = r.Hash;
                b[4] = r.Psl;
                *(int*)(b + 8) = r.Key;
                *(long*)(b + 0x10) = r.Value;
            }
            *(int*)(work + 0x10) = Rh24Size;
            for (var i = 0; i < Rh12Count; i++)
            {
                var r = Rh12s[i];
                var b = buckets12 + r.Slot * 12;
                b[0] = r.Psl;
                *(int*)(b + 4) = r.Key;
                *(int*)(b + 8) = r.Value;
            }
            *(int*)(work + 0x30) = Rh12Size;
            for (var i = 0; i < HubOutputCount; i++)
            {
                var o = HubOutputs[i];
                var h = hubs + o.Index * Hub;
                *(long*)(h + 0x18) = o.F18;
                *(long*)(h + 0x20) = o.F20;
                *(long*)(h + 0x38) = o.F38;
                *(long*)(h + 0x40) = o.F40;
                *(long*)(h + 0x48) = o.F48;
                *(long*)(h + 0x78) = o.F78;
                *(long*)(h + 0x88) = o.F88;
                *(int*)(h + 0x90) = o.F90;
                *(int*)(h + 0x94) = o.F94;
                *(long*)(h + 0x98) = o.F98;
            }
            *(int*)(work + 0x144) = SettledCount;
            *(int*)(work + 0x154) = 0;
            for (var i = 0; i < HubOutputCount; i++)
            {
                var province = HubOutputs[i].Pushed;
                if (province >= 0) calls.Push(work + 0x148, &province);
            }
            return true;
        }

        private static bool Same(byte* a, byte* b, int bytes)
        {
            for (var i = 0; i < bytes; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static bool Miss()
        {
            Interlocked.Increment(ref Misses);
            return false;
        }
    }
}
