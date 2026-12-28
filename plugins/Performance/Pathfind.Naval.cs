using System.Numerics;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

internal sealed unsafe partial class Pathfind
{
    // ---- the navy's pathfinder (the game's FindNavalPath and CanNavalPathTraverse) ----

    [Function(CallingConventions.Microsoft)] internal delegate void NavalFn(nint start, nint goal, nint outPath, int numProvs, nint ctx);
    [Function(CallingConventions.Microsoft)] internal delegate byte TraverseFn(nint from, nint to, nint ctx);

    private const int MostProvs = 262144, MostCanals = 32, MostMemoRegions = 512, MemoSlots = 2048, MostMemoPath = 128, MostRegions = 1024;
    private const ulong Golden = 0x9E3779B97F4A7C15, Mix = 0xBF58476D1CE4E5B9, Third = 0x94D049BB133111EB;

    // A province: its id at 0xA4, its geography at 0xB8 and its naval region at 0xC8. A geography: its edges at 0x70,
    // 0x30 bytes each (a canal at 0, the other province's id at 8, the distance at 0x18), their count at 0x7C, its
    // position at 0xB8 and 0xBC, its penalty at 0xC0, the sea province a port lies on at 0xC8 and bit 0 of 0xD2 on land.
    private const int Id = 0xA4, Geo = 0xB8, Region = 0xC8, EdgeList = 0x70, Degree = 0x7C, X = 0xB8, Y = 0xBC, Penalty = 0xC0, PortSea = 0xC8;
    private const int Ports = 0x698; // the game state's port manager

    /// <summary>A node of a found path as the game's own reconstruction reads it: the province, the node before it, then its costs.</summary>
    internal struct Node24 { internal nint Prov, Before; internal uint F, G; }

    /// <summary>The game's functions the search calls: whether a canal may be passed (the canal, the context's canal owner), a province's port (0 without one), and how a path ending at a node is written.</summary>
    internal readonly struct NavalCalls
    {
        internal readonly delegate* unmanaged<nint, nint, byte> CanalOk;
        internal readonly delegate* unmanaged<nint, nint> HasPort;
        internal readonly delegate* unmanaged<Node24*, nint, int, void> Reconstruct;

        internal NavalCalls(delegate* unmanaged<nint, nint, byte> canalOk, delegate* unmanaged<nint, nint> hasPort, delegate* unmanaged<Node24*, nint, int, void> reconstruct)
        {
            CanalOk = canalOk;
            HasPort = hasPort;
            Reconstruct = reconstruct;
        }
    }

    /// <summary>What a search reads of the map.</summary>
    internal struct NavalMap
    {
        /// <summary>The map's provinces by id.</summary>
        internal byte** Provs;
        internal int Count;
        /// <summary>The sea distances: the map's width is the int at 0x40.</summary>
        internal byte* Distances;
        /// <summary>The port manager's set of provinces with a port: buckets of 0x18 bytes, one more than the mask and as many more after them.</summary>
        internal byte* Ports; internal long PortMask; internal byte* PortsEnd;
    }

    /// <summary>A province of the compact graph: where it is, its edges and its region.</summary>
    private struct Prov
    {
        internal int X, Y;
        internal uint Begin;
        internal ushort Edges;
        internal byte Land;
        internal byte* Region;
        internal int RegionId, PortSea;
    }

    /// <summary>An edge of the compact graph: where it leads, what it costs, and its canal by the graph's number (255 without one, 254 with one of more than the graph keeps count of).</summary>
    private struct Edge { internal int To, Step; internal nint Canal; internal byte Index; }

    /// <summary>A found path, taken again while the hour, the canals, the two regions allowed and the regions' accesses are the same and its ports are still there.</summary>
    private sealed class Memo
    {
        internal ulong Epoch;
        internal int Start, Goal;
        internal uint Canals;
        internal byte Flags, Found;
        internal ushort Length;
        internal byte* Allow1, Allow2;
        internal readonly ulong[] Access = new ulong[MostMemoRegions / 32];
        internal readonly ushort[] Path = new ushort[MostMemoPath];
    }

    /// <summary>The thread's compact graph of the map, made over when the map changes.</summary>
    private sealed class Graph
    {
        internal Prov[] Provs = [];
        internal Edge[] Edges = [];
        internal int Count;
        internal uint[] Sea = [];                      // for each province, one province of the waters it lies on
        internal ulong[] Regions = [];                 // for each region, 16 words with a bit per region next to it over sea
        internal readonly nint[] Canals = new nint[MostCanals];
        internal Memo?[]? Memo;
        internal int CanalCount, MostRegion, NoRegion, Words;
        internal bool Symmetric, RegionsValid, CanalOverflow;
        internal byte** Keys; internal byte* First, SeaObject; internal int Number; internal ulong Session, Builds;

        /// <summary>
        /// Takes the map's provinces over: each one's position, whether it is land, its region and the sea its port lies on; every
        /// edge a fleet may take (not from land to land, only through a port) with what it costs (the distance in whole steps,
        /// two for a last part of one, and the province's penalty); which provinces share waters; which regions lie next to
        /// which over sea; and whether every edge is there both ways with the same canal.
        /// </summary>
        internal void Rebuild(byte** provs, int n, byte* distances, ulong session)
        {
            Provs = new Prov[n];
            Count = 0;
            CanalCount = 0;
            CanalOverflow = false;
            var most = -1;
            var valid = true;
            for (var u = 0; u < n; u++)
            {
                var p = provs[u];
                if (p == null) continue;
                var geo = *(byte**)(p + Geo);
                if (geo == null) continue;
                var region = *(byte**)(p + Region);
                var land = (byte)(geo[0xD2] & 1);
                var regionId = region != null ? *(int*)(region + 0x58) : -1;
                Provs[u] = new Prov
                {
                    X = *(int*)(geo + X), Y = *(int*)(geo + Y), Land = land, Region = region, RegionId = regionId,
                    PortSea = land != 0 ? *(int*)(geo + PortSea) : u,
                };
                if (region == null) continue;
                if (regionId < 0 || regionId >= MostRegions - 1) valid = false;
                else if (regionId > most) most = regionId;
            }
            for (var u = 0; u < n; u++)
            {
                var p = provs[u];
                if (p == null) continue;
                var geo = *(byte**)(p + Geo);
                if (geo == null) continue;
                var degree = *(int*)(geo + Degree);
                var land = (geo[0xD2] & 1) != 0;
                var port = *(int*)(geo + PortSea);
                var penalty = *(int*)(geo + Penalty);
                var begin = Count;
                if (degree > 0)
                    for (var e = *(byte**)(geo + EdgeList); e < *(byte**)(geo + EdgeList) + degree * 0x30L; e += 0x30)
                    {
                        var v = *(int*)(e + 8);
                        if ((uint)v >= (uint)n) continue;
                        var other = provs[v];
                        if (other == null) continue;
                        var otherGeo = *(byte**)(other + Geo);
                        if (otherGeo == null) continue;
                        var toLand = (otherGeo[0xD2] & 1) != 0;
                        if (land && toLand || land && port != v || toLand && *(int*)(otherGeo + PortSea) != u) continue;
                        var distance = *(long*)(e + 0x18);
                        var whole = distance / 100000;
                        var step = (distance - whole * 100000 > 0 ? 2 : 1) + penalty + (int)whole;
                        if (step < 0) continue;
                        var canal = *(nint*)e;
                        byte index = 0xFF;
                        if (canal != 0)
                        {
                            index = 0xFE;
                            var c = 0;
                            while (c < CanalCount && Canals[c] != canal) c++;
                            if (c < CanalCount) index = (byte)c;
                            else if (CanalCount < MostCanals)
                            {
                                Canals[CanalCount] = canal;
                                index = (byte)CanalCount++;
                            }
                            else CanalOverflow = true;
                        }
                        if (Count == Edges.Length) Array.Resize(ref Edges, Math.Max(16, Edges.Length * 2));
                        Edges[Count++] = new Edge { To = v & 0xFFFFFF, Step = step, Canal = canal, Index = index };
                    }
                Provs[u].Begin = (uint)begin;
                Provs[u].Edges = (ushort)Math.Min(Count - begin, 65535);
            }
            Sea = new uint[n];
            for (var i = 0; i < n; i++) Sea[i] = (uint)i;
            RegionsValid = valid && most >= 0;
            MostRegion = most;
            NoRegion = most + 1;
            Words = RegionsValid ? (NoRegion + 64) >> 6 : 0;
            Regions = RegionsValid ? new ulong[(NoRegion + 1) * 16] : [];
            var symmetric = true;
            for (var u = 0; u < n; u++)
            {
                var begin = Provs[u].Begin;
                var count = Provs[u].Edges;
                var sea = Provs[u].Land == 0;
                var ru = Provs[u].Region != null ? Provs[u].RegionId : NoRegion;
                for (uint k = 0; k < count; k++)
                {
                    var edge = Edges[begin + k];
                    var v = edge.To;
                    var a = Root(Sea, (uint)u);
                    var b = Root(Sea, (uint)v);
                    if (a != b) Sea[b] = a;
                    if (RegionsValid && sea && Provs[v].Land == 0)
                    {
                        var rv = Provs[v].Region != null ? Provs[v].RegionId : NoRegion;
                        Regions[ru * 16 + ((uint)rv >> 6)] |= 1UL << (rv & 63);
                    }
                    if (!symmetric) continue;
                    var back = Provs[v].Begin;
                    var found = false;
                    for (uint j = 0; j < Provs[v].Edges && !found; j++)
                        found = Edges[back + j].To == u && Edges[back + j].Canal == edge.Canal;
                    symmetric = found;
                }
            }
            for (var i = 0; i < n; i++) Sea[i] = Root(Sea, (uint)i);
            Symmetric = symmetric;
            Keys = provs;
            First = n > 0 ? provs[0] : null;
            SeaObject = distances;
            Number = n;
            Session = session;
            Builds++;
        }
    }

    /// <summary>A thread's search state: a stamp per province (the search's generation, with 1 for open and 3 for closed), the nodes, the heap and the path found, kept between searches.</summary>
    private sealed class Scratch
    {
        internal uint[] Stamp = [], F = [], G = [];
        internal int[] Parent = [], Forward = [];
        internal List<int> Back = [];
        internal (long F, int Id)[] Heap = [];
        internal uint Gen;
        internal Node24[] Long = [];

        internal void Grow(int need)
        {
            var n = Stamp.Length > 0 ? Stamp.Length : 16384;
            while (n < need) n *= 2;
            Stamp = new uint[n];
            F = new uint[n];
            G = new uint[n];
            Parent = new int[n];
            Gen = 0;
            if (Heap.Length < n) Heap = new (long, int)[n];
        }
    }

    [ThreadStatic] private static Scratch? _scratch;
    [ThreadStatic] private static Graph? _graph;
    /// <summary>How many naval searches ran on the thread: a remembered path taken again is not one, which is what the tests tell them apart by.</summary>
    [ThreadStatic] private static int _searches;
    internal static int Searches => _searches;

    /// <summary>Where the pathfinder's code in [<paramref name="from"/>, <paramref name="to"/>) reaches: the global holding the sea distances, the path's reconstruction, and the check of whether a fleet may go from one province to another.</summary>
    internal static (nint Distances, nint Reconstruct, nint Traverse) ReadNaval(nint from, nint to) =>
        // mov rax,[sea distances]; mov r12d,[rax+40h]: the map's width.
        (Global(from, to, [0x44, 0x8B, 0x60, 0x40]),
            Callee(from, to, [0x48, 0x8B, 0x55, 0x6F, 0x49, 0x8B, 0xCA, 0xE8]),
            Callee(from, to, [0x4C, 0x8B, 0x45, 0x7F, 0x49, 0x8B, 0xD5, 0x49, 0x8B, 0xC9, 0xE8]));

    /// <summary>What the traverse check's code in [<paramref name="from"/>, <paramref name="to"/>) calls: whether a canal may be passed, and whether a province has a port.</summary>
    internal static (nint CanalOk, nint HasPort) ReadTraverse(nint from, nint to)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        ReadOnlySpan<byte> port = [0x41, 0x39, 0x85, 0xC8, 0, 0, 0, 0x75];
        ReadOnlySpan<byte> call = [0x48, 0x8B, 0xCF, 0xE8];
        for (var i = 0; i + 17 <= code.Length; i++)
            if (code.Slice(i, 8).SequenceEqual(port) && code.Slice(i + 9, 4).SequenceEqual(call))
                return (Callee(from, to, [0x49, 0x8B, 0x50, 0x08, 0xE8]), from + i + 12 + 5 + MemoryMarshal.Read<int>(code[(i + 13)..]));
        throw new InvalidOperationException("the naval traverse check does not show its port lookup");
    }

    /// <summary>The function called right after the first <paramref name="opcode"/> in [<paramref name="from"/>, <paramref name="to"/>).</summary>
    private static nint Callee(nint from, nint to, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + opcode.Length + 5 <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length + 5 + MemoryMarshal.Read<int>(code[(i + opcode.Length)..]);
        throw new InvalidOperationException($"the call after {Convert.ToHexString(opcode)} is not there");
    }

    private void Naval(nint start, nint goal, nint outPath, int numProvs, nint ctx)
    {
        if (start == 0 || goal == 0) return;
        var calls = _calls;
        if (start == goal)
        {
            Node24 single = new() { Prov = start };
            calls.Reconstruct(&single, outPath, 1);
            return;
        }
        if (numProvs <= 0 || numProvs > MostProvs || (uint)*(int*)(start + Id) >= (uint)numProvs || (uint)*(int*)(goal + Id) >= (uint)numProvs)
        {
            _naval!.OriginalFunction(start, goal, outPath, numProvs, ctx);
            return;
        }
        var gs = *(byte**)_game.GameState;
        // The map's provinces: the game state's (at +8) vtable slot 2 returns where their array is.
        var provs = *((delegate* unmanaged<byte*, byte***>)(*(nint**)*(nint*)(gs + 8))[2])(gs + 8);
        NavalMap map = new() { Provs = provs, Count = numProvs, Distances = *(byte**)_seaDist };
        var ports = *(byte**)(gs + Ports);
        map.Ports = ports != null ? *(byte**)(ports + 0x28) : null;
        map.PortMask = ports != null ? *(int*)(ports + 0x34) : -1;
        map.PortsEnd = map.Ports != null && map.PortMask >= 0 ? map.Ports + (map.PortMask + 1 + ports[0x38]) * 0x18 : null;
        Naval(map, (byte*)ctx, *(int*)(start + Id), *(int*)(goal + Id), outPath, Volatile.Read(ref _hour), Volatile.Read(ref _session), calls, _navalRefusals, _navalMemory);
    }

    /// <summary>
    /// Whether a fleet may go from province <paramref name="from"/> to <paramref name="to"/>: not from land to land, only through its port, only through an open canal, only into a region it may enter, and onto land only at a port.
    /// </summary>
    internal static byte Traverse(nint from, nint to, nint ctx, in NavalCalls calls)
    {
        var fromGeo = *(byte**)(from + Geo);
        var toGeo = *(byte**)(to + Geo);
        bool fromLand = (fromGeo[0xD2] & 1) != 0, toLand = (toGeo[0xD2] & 1) != 0;
        if (fromLand && toLand) return 0;
        var toId = *(int*)(to + Id);
        if (fromLand && *(int*)(fromGeo + PortSea) != toId || toLand && *(int*)(toGeo + PortSea) != *(int*)(from + Id)) return 0;
        var degree = *(int*)(fromGeo + Degree);
        if (degree > 0)
            for (var e = *(byte**)(fromGeo + EdgeList); e < *(byte**)(fromGeo + EdgeList) + degree * 0x30L; e += 0x30)
                if (*(int*)(e + 8) == toId)
                {
                    var canal = *(nint*)e;
                    if (canal != 0 && calls.CanalOk(canal, *(nint*)(ctx + 8)) == 0) return 0;
                    break;
                }
        if (!RegionAllowed((byte*)to, (byte*)ctx)) return 0;
        return !toLand || calls.HasPort(to) != 0 ? (byte)1 : (byte)0;
    }

    /// <summary>Whether a province lies in a region the context lets a fleet enter: no region is checked, or it is one of the two allowed, or the country's access to it is not closed (nor only yellow when those are avoided).</summary>
    internal static bool RegionAllowed(byte* to, byte* ctx)
    {
        if (ctx[0x18] == 0) return true;
        var region = *(byte**)(to + Region);
        if (region == null || region == *(byte**)(ctx + 0x20) || region == *(byte**)(ctx + 0x28)) return true;
        var access = (*(byte**)(*(nint*)ctx + 0xB0))[*(int*)(region + 0x58)];
        if (access == 2) return false;
        return !(ctx[0x19] != 0 && access == 1);
    }

    /// <summary>Whether province <paramref name="id"/> is in the port manager's set: the game's lookup in a hash table of 0x18-byte buckets, a province's id at 8 and its port at 0x10.</summary>
    internal static bool Port(byte* buckets, long mask, byte* end, int id)
    {
        if (buckets == null || mask < 0) return false;
        var h = (uint)id;
        h = (h ^ h >> 16) * 0x45D9F3B;
        h = (h ^ h >> 16) * 0x45D9F3B;
        h ^= h >> 16;
        var b = buckets + (mask & (long)(int)h) * 0x18;
        uint probe = 1;
        if (b == end || b[4] < probe || b[4] == 0xFF) return false;
        do
        {
            if (*(int*)(b + 8) == id) return *(long*)(b + 0x10) != 0;
            b += 0x18;
            probe++;
        } while (b != end && probe <= b[4] && b[4] != 0xFF);
        return false;
    }

    /// <summary>
    /// The game's own search from province <paramref name="start"/> to <paramref name="goal"/>: least estimated cost first, every edge of
    /// the thread's graph checked for its canal, its region and its port as the game checks them. Waters that do not touch, a goal
    /// that cannot be entered and a goal in a region the start's cannot reach are refused without a search; a path found this hour is
    /// taken again while its ports are still there. Whether a path was written to <paramref name="outPath"/>. Without
    /// <paramref name="refusals"/> only a land goal without a port is refused; without <paramref name="memory"/> every
    /// canal is asked of the game and nothing is taken again.
    /// </summary>
    internal static bool Naval(NavalMap map, byte* ctx, int start, int goal, nint outPath, ulong hour, ulong session, NavalCalls calls, bool refusals = true, bool memory = true)
    {
        var ng = _graph ??= new Graph();
        if (ng.Keys != map.Provs || ng.Number != map.Count || ng.SeaObject != map.Distances || ng.First != map.Provs[0] || ng.Session != session)
            ng.Rebuild(map.Provs, map.Count, map.Distances, session);
        var provs = ng.Provs;
        var edges = ng.Edges;
        var goalX = provs[goal].X;
        var goalY = provs[goal].Y;
        var canalCtx = *(nint*)(ctx + 8);
        bool regions = ctx[0x18] != 0, yellow = ctx[0x19] != 0;
        var allow1 = regions ? *(byte**)(ctx + 0x20) : null;
        var allow2 = regions ? *(byte**)(ctx + 0x28) : null;
        var access = regions ? *(byte**)(*(nint*)ctx + 0xB0) : null;
        int width = *(int*)(map.Distances + 0x40), half = width / 2;
        var ports = map.Ports != null && map.PortMask >= 0;
        var mask = memory && !ng.CanalOverflow;
        uint canals = 0;
        if (mask)
            for (var c = 0; c < ng.CanalCount; c++)
                if (calls.CanalOk(ng.Canals[c], canalCtx) != 0) canals |= 1u << c;

        bool Port(int v) => ports ? Pathfind.Port(map.Ports, map.PortMask, map.PortsEnd, v) : calls.HasPort((nint)map.Provs[v]) != 0;
        bool Canal(Edge e) => e.Index == 0xFF || (mask && e.Index < MostCanals ? (canals >> e.Index & 1) != 0 : calls.CanalOk(e.Canal, canalCtx) != 0);
        bool Closed(byte* region, int id)
        {
            if (region == null || region == allow1 || region == allow2 || id < 0) return false;
            var acc = access[id];
            return acc == 2 || (yellow && acc == 1);
        }
        bool Enterable(int v) => !Closed(provs[v].Region, provs[v].RegionId) && (provs[v].Land == 0 || Port(v));

        if (refusals)
        {
            if (ng.Sea[start] != ng.Sea[goal]) return false;
            if (!Enterable(goal)) return false;
            if (ng.Symmetric)
            {
                // Every edge is there both ways: a goal with no enterable province before it has no path.
                var last = provs[goal];
                var before = false;
                for (var k = 0u; k < last.Edges && !before; k++)
                    if (Canal(edges[last.Begin + k]) && (edges[last.Begin + k].To == start || Enterable(edges[last.Begin + k].To))) before = true;
                if (!before) return false;
            }
        }
        else if (provs[goal].Land != 0 && !Port(goal)) return false;

        var memo = mask && map.Ports != null && (!regions || (ng.RegionsValid && ng.MostRegion < MostMemoRegions));
        Span<ulong> accessNow = stackalloc ulong[MostMemoRegions / 32];
        accessNow.Clear();
        var memoEpoch = 0ul;
        var slot = 0;
        var flags = (byte)((regions ? 1 : 0) | (yellow ? 2 : 0));
        if (memo)
        {
            ng.Memo ??= new Memo[MemoSlots];
            memoEpoch = hour * Golden ^ ng.Builds * Mix ^ session * Third;
            if (memoEpoch == 0) memoEpoch = 1;
            ulong h = ((ulong)(uint)start << 32) | (uint)goal;
            h ^= canals * Golden;
            h ^= (ulong)flags * Mix;
            h ^= (ulong)allow1 ^ ((ulong)allow2 << 1);
            if (regions)
            {
                for (var r = 0; r <= ng.MostRegion; r++)
                    accessNow[r >> 5] |= (ulong)(access[r] == 2 ? 2 : access[r] == 1 ? 1 : 0) << ((r & 31) * 2);
                for (var w = 0; w < (ng.MostRegion >> 5) + 1; w++)
                {
                    h ^= accessNow[w] * Golden;
                    h = (h ^ h >> 30) * Mix;
                }
            }
            else h = (h ^ h >> 30) * Mix;
            slot = (int)((h ^ h >> 32) & (MemoSlots - 1));
            var me = ng.Memo[slot];
            if (me != null && me.Epoch == memoEpoch && me.Found != 0 && me.Length > 0 && me.Start == start && me.Goal == goal && me.Canals == canals
                && me.Flags == flags && me.Allow1 == allow1 && me.Allow2 == allow2 && (!regions || accessNow.SequenceEqual(me.Access)))
            {
                // The path's ports may have gone since it was found: its land provinces are asked again.
                var sc = _scratch ??= new Scratch();
                Array.Resize(ref sc.Forward, me.Length);
                for (var i = 0; i < me.Length; i++) sc.Forward[i] = me.Path[i];
                var portsThere = true;
                for (var i = 1; i < me.Length && portsThere; i++) portsThere = provs[sc.Forward[i]].Land == 0 || Port(sc.Forward[i]);
                if (portsThere)
                {
                    Write(sc.Forward.AsSpan(0, me.Length), map.Provs, outPath, sc, calls);
                    return true;
                }
            }
        }

        if (memory && regions && ng.RegionsValid)
        {
            bool startLand = provs[start].Land != 0, goalLand = provs[goal].Land != 0;
            var seaStart = startLand ? provs[start].PortSea : start;
            var seaGoal = goalLand ? provs[goal].PortSea : goal;
            if ((uint)seaStart < (uint)map.Count && (uint)seaGoal < (uint)map.Count && provs[seaStart].Land == 0 && provs[seaGoal].Land == 0
                && !(goalLand && seaGoal == start) && !Reach(ng, access, yellow, allow1, allow2, seaStart, seaGoal, startLand, goalLand))
            {
                Forget(ng, memo, slot, memoEpoch, start, goal);
                return false;
            }
        }

        var scratch = _scratch ??= new Scratch();
        if (map.Count > scratch.Stamp.Length) scratch.Grow(map.Count);
        _searches++;
        var gen = scratch.Gen + 4;
        if (gen == 0)
        {
            Array.Clear(scratch.Stamp);
            gen = 4;
        }
        scratch.Gen = gen;
        uint open = gen | 1, closed = gen | 3;
        var stamp = scratch.Stamp;
        var f = scratch.F;
        var g = scratch.G;
        var parent = scratch.Parent;
        var heap = scratch.Heap;
        var size = 1;
        stamp[start] = closed;
        g[start] = 0;
        f[start] = 0;
        parent[start] = -1;
        heap[0] = (0, start);
        while (size > 0)
        {
            var u = heap[0].Id;
            size--;
            if (size > 0) Down(heap, size);
            if (u == goal)
            {
                // The path from its end, then from its start.
                scratch.Back.Clear();
                var fits = true;
                for (var at = goal; at != -1; at = parent[at])
                {
                    scratch.Back.Add(at);
                    fits &= (uint)at <= ushort.MaxValue;
                }
                var length = scratch.Back.Count;
                Array.Resize(ref scratch.Forward, length);
                for (var i = 0; i < length; i++) scratch.Forward[i] = scratch.Back[length - 1 - i];
                if (memo && fits && length <= MostMemoPath)
                {
                    var me = ng.Memo![slot] ??= new Memo();
                    me.Epoch = memoEpoch;
                    me.Start = start;
                    me.Goal = goal;
                    me.Canals = canals;
                    me.Flags = flags;
                    me.Found = 1;
                    me.Length = (ushort)length;
                    me.Allow1 = allow1;
                    me.Allow2 = allow2;
                    if (regions) accessNow.CopyTo(me.Access);
                    for (var i = 0; i < length; i++) me.Path[i] = (ushort)scratch.Forward[i];
                }
                Write(scratch.Forward.AsSpan(0, length), map.Provs, outPath, scratch, calls);
                return true;
            }
            stamp[u] = closed;
            var pu = provs[u];
            if (pu.Edges == 0) continue;
            var ug = g[u];
            for (var k = 0u; k < pu.Edges; k++)
            {
                var e = edges[pu.Begin + k];
                var v = e.To;
                var state = stamp[v];
                if (state == closed) continue;
                var gNew = ug + (uint)e.Step;
                var isOpen = state == open;
                var gOld = isOpen ? g[v] : 0x7FFFFFFF;
                if (gNew >= gOld) continue;
                if (!Canal(e)) continue;
                var pv = provs[v];
                if (Closed(pv.Region, pv.RegionId) || (pv.Land != 0 && !Port(v))) continue;
                uint h;
                if (!isOpen)
                {
                    var dy = goalY - pv.Y;
                    var dx = goalX - pv.X;
                    if (dx < -half) dx += width;
                    if (dx > half) dx -= width;
                    var d2 = dx * dx + dy * dy;
                    h = d2 < 0 ? 0 : (uint)Math.Sqrt(d2);
                }
                else h = f[v] - gOld;
                var fNew = h + gNew;
                g[v] = gNew;
                f[v] = fNew;
                parent[v] = u;
                stamp[v] = open;
                if (size >= heap.Length)
                {
                    Array.Resize(ref heap, Math.Max(heap.Length * 2, size + 1));
                    scratch.Heap = heap;
                }
                Push(heap, ref size, fNew, v);
            }
        }
        Forget(ng, memo, slot, memoEpoch, start, goal);
        return false;
    }

    /// <summary>Ends the memory of a path that is not there any more.</summary>
    private static void Forget(Graph ng, bool memo, int slot, ulong epoch, int start, int goal)
    {
        if (!memo) return;
        var me = ng.Memo![slot];
        if (me != null && me.Epoch == epoch && me.Start == start && me.Goal == goal) me.Epoch = 0;
    }

    /// <summary>Hands the game the path, from its start, as a chain of nodes ending in its last province.</summary>
    private static void Write(ReadOnlySpan<int> path, byte** provs, nint outPath, Scratch sc, in NavalCalls calls)
    {
        if (path.Length <= MostMemoPath)
        {
            Node24* chain = stackalloc Node24[MostMemoPath];
            Chain(path, provs, chain);
            calls.Reconstruct(chain + path.Length - 1, outPath, 1);
        }
        else
        {
            Array.Resize(ref sc.Long, path.Length);
            fixed (Node24* chain = sc.Long)
            {
                Chain(path, provs, chain);
                calls.Reconstruct(chain + path.Length - 1, outPath, 1);
            }
        }
    }

    private static void Chain(ReadOnlySpan<int> path, byte** provs, Node24* chain)
    {
        for (var i = 0; i < path.Length; i++)
            chain[i] = new Node24 { Prov = (nint)provs[path[i]], Before = i > 0 ? (nint)(chain + i - 1) : 0 };
    }

    /// <summary>Whether the sea province a search starts on lies in a region that reaches the goal's over the regions the fleet may enter.</summary>
    private static bool Reach(Graph ng, byte* access, bool yellow, byte* allow1, byte* allow2, int from, int to, bool fromLand, bool toLand)
    {
        Span<ulong> allowed = stackalloc ulong[MostRegions / 64];
        allowed.Clear();
        for (var r = 0; r <= ng.MostRegion; r++)
            if (access[r] == 0 || (!yellow && access[r] == 1)) allowed[r >> 6] |= 1UL << (r & 63);
        allowed[ng.NoRegion >> 6] |= 1UL << (ng.NoRegion & 63);
        for (var a = 0; a < 2; a++)
        {
            var region = a == 0 ? allow1 : allow2;
            if (region == null) continue;
            var r = *(int*)(region + 0x58);
            if ((uint)r <= (uint)ng.MostRegion) allowed[r >> 6] |= 1UL << (r & 63);
        }
        var fromRegion = ng.Provs[from].Region != null ? ng.Provs[from].RegionId : ng.NoRegion;
        var toRegion = ng.Provs[to].Region != null ? ng.Provs[to].RegionId : ng.NoRegion;
        var fw = fromRegion >> 6;
        var fbit = 1UL << (fromRegion & 63);
        var tw = toRegion >> 6;
        var tbit = 1UL << (toRegion & 63);
        if (fromLand && (allowed[fw] & fbit) == 0 || toLand && (allowed[tw] & tbit) == 0) return false;
        if (fromRegion == toRegion) return true;
        Span<ulong> seen = stackalloc ulong[MostRegions / 64], frontier = stackalloc ulong[MostRegions / 64], next = stackalloc ulong[MostRegions / 64];
        seen.Clear();
        frontier.Clear();
        seen[fw] |= fbit;
        frontier[fw] |= fbit;
        for (; ; )
        {
            next.Clear();
            var any = false;
            for (var w = 0; w < ng.Words; w++)
                for (var bits = frontier[w]; bits != 0; bits &= bits - 1)
                {
                    var row = ((w << 6) + BitOperations.TrailingZeroCount(bits)) * 16;
                    for (var j = 0; j < ng.Words; j++)
                    {
                        var add = ng.Regions[row + j] & allowed[j] & ~seen[j];
                        if (add == 0) continue;
                        next[j] |= add;
                        seen[j] |= add;
                        any = true;
                    }
                }
            if ((seen[tw] & tbit) != 0) return true;
            if (!any) return false;
            next.CopyTo(frontier);
        }
    }

    /// <summary>A new entry at the end of the heap moves up over the greater ones (its equals too: the game's own order).</summary>
    private static void Push((long F, int Id)[] heap, ref int size, long f, int id)
    {
        var pos = size++;
        heap[pos] = (f, id);
        while (pos > 0)
        {
            var above = (pos - 1) >> 1;
            if (heap[above].F < heap[pos].F) break;
            (heap[above], heap[pos]) = (heap[pos], heap[above]);
            pos = above;
        }
    }

    /// <summary>The last entry takes the place of the first, which went out, and moves down over the smaller ones (the right one first among equals).</summary>
    private static void Down((long F, int Id)[] heap, int size)
    {
        var hole = heap[size];
        var at = 0;
        for (; ; )
        {
            var left = (at << 1) + 1;
            if (left >= size) break;
            var right = left + 1;
            var lf = heap[left].F;
            int pick;
            if (right < size)
            {
                var rf = heap[right].F;
                if (hole.F < lf && hole.F < rf) break;
                pick = lf < rf ? left : right;
            }
            else
            {
                if (hole.F < lf) break;
                pick = left;
            }
            heap[at] = heap[pick];
            at = pick;
        }
        heap[at] = hole;
    }

    /// <summary>The one province standing for the waters <paramref name="x"/> lies on; the way there is shortened as it is found.</summary>
    private static uint Root(uint[] sea, uint x)
    {
        while (sea[x] != x)
        {
            sea[x] = sea[sea[x]];
            x = sea[x];
        }
        return x;
    }

}
