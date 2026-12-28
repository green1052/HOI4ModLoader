using System.Buffers;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

internal sealed unsafe partial class Pathfind
{
    // ---- the states' pathfinder (the game's FindStatePath) ----

    [Function(CallingConventions.Microsoft)] internal delegate byte StateFn(nint alloc, nint starts, nint target, nint outPath, int maxStateId, int maxDepth, nint predCtx, nint edgePred);
    [Function(CallingConventions.Microsoft)] internal delegate byte PassesFn(nint self, nint state, nint ctx);
    private IHook<PassesFn>? _check;

    private const int MostStates = 65536, MostStamps = 4096, StateId = 0x58, Definition = 0x30, Owner = 0xCC;
    private const long NoPath = 0x53E2D620FB40;

    // A state's definition: its neighbours' ids at 0x110 and their count at 0x11C, and its position at 0x148 and 0x14C.

    /// <summary>A node of a found way as the game's own reconstruction reads it: the costs, the state, the node before it and how far it is from a start.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Node40 { internal long F, G; internal nint State; internal Node40* Before; internal int Depth; }

    /// <summary>What a state search reads of the game.</summary>
    internal struct StateWorld
    {
        /// <summary>The states by id.</summary>
        internal byte** States;
        internal int Count;
        /// <summary>The sea distances: the map's width is the int at 0x40.</summary>
        internal byte* Distances;
        /// <summary>The game state's table from a tag to the country's index, and its countries.</summary>
        internal int* TagToIndex;
        internal byte** Countries;
        /// <summary>The game's own check whether one state may pass to the next (state, next, context): with a context the search makes it itself.</summary>
        internal nint Passes;
    }

    /// <summary>
    /// A thread's search state, kept between searches: the nodes in native memory (their pointers are handed to the game), a
    /// generation per state for the nodes and for the states gone over, the heap, which states share land, and a stamp per
    /// country for the passes check.
    /// </summary>
    private sealed class StateScratch
    {
        internal Node40* Nodes;
        internal uint[] NodeGen = [], VisGen = [];
        internal int Capacity;
        internal uint Gen;
        internal (long F, int Id)[] Heap = [];
        internal uint[] Land = [];
        internal byte** LandKeys;
        internal int LandCount;
        internal byte* LandFirst, LandDefinition;
        internal ulong LandSession;
        internal bool LandValid;
        internal readonly uint[] Stamps = new uint[MostStamps];
        internal uint StampGen;

        internal void Grow(int need)
        {
            var n = Capacity > 0 ? Capacity : 2048;
            while (n < need) n <<= 1;
            var nodes = (Node40*)NativeMemory.AllocZeroed((nuint)(n * sizeof(Node40)));
            NodeGen = new uint[n];
            VisGen = new uint[n];
            Capacity = n;
            Gen = 0;
            NativeMemory.Free(Nodes);
            Nodes = nodes;
        }

        /// <summary>The search's generation; the stamps start over when it runs out.</summary>
        internal uint NextGen()
        {
            if (++Gen == 0)
            {
                Array.Clear(NodeGen);
                Array.Clear(VisGen);
                Gen = 1;
            }
            return Gen;
        }

        /// <summary>The passes check's generation; the stamps start over when it runs out.</summary>
        internal uint NextStampGen()
        {
            StampGen += 4;
            if (StampGen == 0)
            {
                Array.Clear(Stamps);
                StampGen = 4;
            }
            return StampGen;
        }
    }

    [ThreadStatic] private static StateScratch? _states;

    private byte State(nint alloc, nint starts, nint target, nint outPath, int maxStateId, int maxDepth, nint predCtx, nint edgePred)
    {
        var count = *(int*)(starts + 0x0C);
        if (count == 0 || target == 0) return 0;
        var gs = *(byte**)_game.GameState;
        StateWorld w = new()
        {
            States = *(byte***)(gs + 0x2C8), Count = *(int*)(gs + 0x2D4), Distances = *(byte**)_seaDist,
            TagToIndex = *(int**)(gs + _game.TagToIndex), Countries = *(byte***)(gs + _game.Countries), Passes = _passes,
        };
        return State(ref w, starts, count, target, outPath, maxStateId, maxDepth, predCtx, edgePred, Volatile.Read(ref _session), (delegate* unmanaged<Node40*, nint, int, void>)_reconstruct, _stateRefusals)
            ? (byte)1 : (byte)0;
    }

    /// <summary>
    /// The game's check whether a fleet may enter a state (self, state, context), for its other callers: the state's owner against
    /// the context's two tags, then through the tag table instead of the game's own tag comparisons.
    /// </summary>
    private byte Passes(nint self, nint state, nint ctx)
    {
        var gs = *(byte**)_game.GameState;
        return Passes((byte*)state, (byte*)ctx, *(int**)(gs + _game.TagToIndex), *(byte***)(gs + _game.Countries));
    }

    /// <summary>
    /// Whether a fleet may enter the state: its owner's tag is one of the context's two (at 0x30 and 0x34), or theirs by the tag
    /// table; else the two countries' relations to the owner must let it.
    /// </summary>
    internal static byte Passes(byte* state, byte* ctx, int* tagToIndex, byte** countries)
    {
        var t1 = *(uint*)(ctx + 0x30);
        var t2 = *(uint*)(ctx + 0x34);
        var tag = *(uint*)(state + Owner);
        if (t1 == tag || t2 == tag) return 1;
        var stateIndex = tag != 0 ? tagToIndex[tag] : 0;
        var i1 = t1 != 0 ? tagToIndex[t1] : 0;
        if (t1 != 0 && tag != 0 && i1 == stateIndex) return 1;
        var i2 = t2 != 0 ? tagToIndex[t2] : 0;
        if (t2 != 0 && tag != 0 && i2 == stateIndex) return 1;
        return RelationsAllow((*(byte***)(*(nint*)(countries[i1] + 0xF88) + 8))[stateIndex], (*(byte***)(*(nint*)(countries[i2] + 0xF88) + 8))[stateIndex])
            ? (byte)1 : (byte)0;
    }

    /// <summary>
    /// Whether two countries' relations to an owner let a fleet pass: both exist, neither is at war with it (a war's byte at
    /// 0x49 off), and nothing is at the second's 0x2F8.
    /// </summary>
    private static bool RelationsAllow(byte* r1, byte* r2)
    {
        if (r1 == null || r2 == null) return false;
        var war1 = *(byte**)(r1 + 0x2E8);
        if (war1 != null && war1[0x49] == 0) return false;
        var war2 = *(byte**)(r2 + 0x2E8);
        return !(war2 != null && war2[0x49] == 0) && *(long*)(r2 + 0x2F8) == 0;
    }

    /// <summary>
    /// The game's own search from the states in <paramref name="starts"/> to <paramref name="target"/>: least estimated cost first, each
    /// step 100000 and the estimate the distance to the target; a state is gone over once, and not deeper than
    /// <paramref name="maxDepth"/>. Starts on other land than the target's, and a target the context's two countries may not
    /// enter, end the search before it begins. Without <paramref name="refusals"/> the passes check is the game's own, called
    /// for every step. Whether a way was written to <paramref name="outPath"/>.
    /// </summary>
    internal static bool State(ref StateWorld w, nint starts, int count, nint target, nint outPath, int maxStateId, int maxDepth, nint predCtx, nint edgePred, ulong session,
        delegate* unmanaged<Node40*, nint, int, void> reconstruct, bool refusals = true)
    {
        var tls = _states ??= new StateScratch();
        var states = w.States;
        var stateCount = w.Count;
        var first = states != null && stateCount > 1 ? states[1] : null;
        var firstDefinition = first != null ? *(byte**)(first + Definition) : null;
        if (refusals && (tls.LandKeys != states || tls.LandCount != stateCount || tls.LandFirst != first || tls.LandDefinition != firstDefinition || tls.LandSession != session))
            Shared(tls, states, stateCount, first, firstDefinition, session);
        var targetId = *(int*)(target + StateId);
        var land = refusals && tls.LandValid && targetId >= 0 && targetId < stateCount;
        var targetLand = land ? tls.Land[targetId] : 0u;
        // The starting states: the array of their pointers is behind the first pointer.
        var begin = *(byte***)starts;
        var inStarts = false;
        var matching = 0;
        for (var i = 0; i < count; i++)
        {
            var s = begin[i];
            if ((nint)s == target) inStarts = true;
            if (!land) continue;
            var id = *(int*)(s + StateId);
            if (id < 0 || id >= stateCount || tls.Land[id] == targetLand) matching++;
        }
        if (land && matching == 0) return false;

        // The game's own passes check, made here: each country's answer is kept for the search.
        var inline = refusals && predCtx != 0 && edgePred == w.Passes;
        uint t1 = 0, t2 = 0;
        var i1 = 0;
        var i2 = 0;
        var tagToIndex = w.TagToIndex;
        byte** relations1 = null, relations2 = null;
        var stampGen = 0u;
        byte Passes(byte* state)
        {
            var tag = *(uint*)(state + Owner);
            if (tag == t1 || tag == t2) return 1;
            var index = tag != 0 ? tagToIndex[tag] : 0;
            if (tag != 0)
            {
                if (t1 != 0 && i1 == index || t2 != 0 && i2 == index) return 1;
                if ((uint)index < MostStamps)
                {
                    var entry = tls.Stamps[index];
                    if ((entry & ~3u) == stampGen) return (byte)(entry & 1);
                }
            }
            var pass = RelationsAllow(relations1[index], relations2[index]);
            if (tag != 0 && (uint)index < MostStamps) tls.Stamps[index] = stampGen | (pass ? 1u : 0u);
            return pass ? (byte)1 : (byte)0;
        }
        if (inline)
        {
            t1 = *(uint*)(predCtx + 0x30);
            t2 = *(uint*)(predCtx + 0x34);
            i1 = t1 != 0 ? tagToIndex[t1] : 0;
            i2 = t2 != 0 ? tagToIndex[t2] : 0;
            relations1 = *(byte***)(*(nint*)(w.Countries[i1] + 0xF88) + 8);
            relations2 = *(byte***)(*(nint*)(w.Countries[i2] + 0xF88) + 8);
            stampGen = tls.NextStampGen();
            if (!inStarts && Passes((byte*)target) == 0) return false;
        }
        if (maxStateId > tls.Capacity) tls.Grow(maxStateId);
        if (tls.Heap.Length < count + 64)
        {
            var n = tls.Heap.Length > 0 ? tls.Heap.Length << 1 : 512;
            while (n < count + 64) n <<= 1;
            tls.Heap = new (long, int)[n];
        }

        var gen = tls.NextGen();
        var nodes = tls.Nodes;
        var nodeGen = tls.NodeGen;
        var visGen = tls.VisGen;
        int width = *(int*)(w.Distances + 0x40), half = width / 2;
        var targetDefinition = *(byte**)(target + Definition);
        var targetX = *(int*)(targetDefinition + 0x148);
        var targetY = *(int*)(targetDefinition + 0x14C);
        var depthLimit = maxDepth > 0 ? maxDepth : int.MaxValue;
        var heap = tls.Heap;
        var size = 0;
        for (var i = 0; i < count; i++)
        {
            var s = begin[i];
            var id = *(int*)(s + StateId);
            if (land && id >= 0 && id < stateCount && tls.Land[id] != targetLand) continue;
            visGen[id] = gen;
            nodeGen[id] = gen;
            nodes[id] = new Node40 { State = (nint)s };
            Push(heap, ref size, 0, id);
        }
        while (size > 0)
        {
            var id = heap[0].Id;
            size--;
            if (size > 0) Down(heap, size);
            var node = nodes + id;
            var state = (byte*)node->State;
            if (state == null) continue;
            if (state == (byte*)target)
            {
                if (outPath != 0) reconstruct(node, outPath, 1);
                return true;
            }
            if (node->Depth >= depthLimit) continue;
            visGen[id] = gen;
            var definition = *(byte**)(state + Definition);
            var degree = *(int*)(definition + 0x11C);
            var neighbours = *(int**)(definition + 0x110);
            var gNext = node->G + 100000;
            var depthNext = node->Depth + 1;
            for (var e = 0; e < degree; e++)
            {
                var nextId = neighbours[e];
                var next = nextId >= 1 && nextId < stateCount ? states[nextId] : null;
                if (next == null) continue;
                var v = *(int*)(next + StateId);
                if (visGen[v] == gen) continue;
                if (inline ? Passes(next) == 0 : ((delegate* unmanaged<nint, nint, nint, byte>)edgePred)((nint)state, (nint)next, predCtx) == 0) continue;
                var vn = nodes + v;
                var isNew = nodeGen[v] != gen || vn->State == 0;
                var oldG = isNew ? NoPath : vn->G;
                if (gNext >= oldG) continue;
                long h;
                if (isNew)
                {
                    var def = *(byte**)(next + Definition);
                    var dy = targetY - *(int*)(def + 0x14C);
                    var dx = targetX - *(int*)(def + 0x148);
                    if (dx < -half) dx += width;
                    if (dx > half) dx -= width;
                    var d2 = dx * dx + dy * dy;
                    h = (long)(d2 <= 1 ? d2 : (int)Math.Sqrt((uint)d2)) * 100000;
                }
                else h = vn->F - oldG;
                var fNext = gNext + h;
                nodeGen[v] = gen;
                vn->F = fNext;
                vn->G = gNext;
                vn->State = (nint)next;
                vn->Before = node;
                vn->Depth = depthNext;
                if (size >= tls.Heap.Length)
                {
                    Array.Resize(ref heap, Math.Max(heap.Length * 2, size + 1));
                    tls.Heap = heap;
                }
                Push(heap, ref size, fNext, v);
            }
        }
        return false;
    }

    /// <summary>
    /// Notes which states share land: they are joined through their neighbours' ids, so a start on other land than the target's
    /// cannot reach it. A state whose id is not its place in the array ends the notes: nothing is shared then.
    /// </summary>
    private static void Shared(StateScratch tls, byte** states, int count, byte* first, byte* firstDefinition, ulong session)
    {
        tls.LandKeys = states;
        tls.LandCount = count;
        tls.LandFirst = first;
        tls.LandDefinition = firstDefinition;
        tls.LandSession = session;
        tls.LandValid = false;
        if (states == null || count <= 1 || count > MostStates) return;
        var land = new uint[count];
        for (var i = 0; i < count; i++) land[i] = (uint)i;
        for (var u = 1; u < count; u++)
        {
            var state = states[u];
            if (state == null) continue;
            if (*(int*)(state + StateId) != u) return;
            var definition = *(byte**)(state + Definition);
            if (definition == null) continue;
            var degree = *(int*)(definition + 0x11C);
            if (degree <= 0) continue;
            var neighbours = *(int**)(definition + 0x110);
            if (neighbours == null) continue;
            for (var e = 0; e < degree; e++)
            {
                var other = neighbours[e];
                if (other < 1 || other >= count || states[other] == null) continue;
                var a = Root(land, (uint)u);
                var b = Root(land, (uint)other);
                if (a != b) land[b] = a;
            }
        }
        for (var i = 0; i < count; i++) land[i] = Root(land, (uint)i);
        tls.Land = land;
        tls.LandValid = true;
    }
}
