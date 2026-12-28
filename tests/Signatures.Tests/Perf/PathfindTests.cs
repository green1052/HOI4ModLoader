using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The two pathfinders on paper, on a map and on states made for the tests: the navy's finds the game's way round a closed
/// canal and a closed region, refuses what cannot be reached, and takes a path found this hour again; the states' finds
/// its way from many starts as far as it may go, making the game's passes check itself.
/// </summary>
public unsafe class PathfindTests
{
    private static nint _closed;
    private static List<int>? _path;
    private static int _asks;

    [UnmanagedCallersOnly] private static byte CanalOk(nint canal, nint ctx) => canal == _closed ? (byte)0 : (byte)1;
    [UnmanagedCallersOnly] private static nint HasPort(nint prov) { _asks++; return *(int*)(prov + 0xA4) == 5 ? prov : 0; }

    [UnmanagedCallersOnly] private static void NavalReconstruct(Pathfind.Node24* last, nint outPath, int depth)
    {
        _path!.Clear();
        for (var node = last; node != null; node = (Pathfind.Node24*)node->Before) _path.Add(*(int*)(node->Prov + 0xA4));
        _path.Reverse();
    }

    /// <summary>The game's own passes check as far as the tests need it: it counts its calls and lets everything through.</summary>
    [UnmanagedCallersOnly] private static byte Asked(nint state, nint next, nint ctx) { _asks++; return 1; }

    [UnmanagedCallersOnly] private static void StateReconstruct(Pathfind.Node40* last, nint outPath, int depth)
    {
        _path!.Clear();
        for (var node = last; node != null; node = node->Before) _path.Add(*(int*)(node->State + 0x58));
        _path.Reverse();
    }

    /// <summary>
    /// A map of six provinces in one zeroed block: land 0 with its port on sea 1, seas 1 to 4, land 5 with its port on sea 4.
    /// Province 3 lies in a region closed to the fleet; the edge 1 → 2 has a canal.
    /// </summary>
    private sealed class Sea : IDisposable
    {
        private readonly byte* _block = (byte*)NativeMemory.AllocZeroed(0x4000);
        private readonly byte* _canal = (byte*)NativeMemory.AllocZeroed(8);
        internal readonly byte** Provs;
        private readonly byte* _regions, _access, _context, _distances;

        internal Sea()
        {
            Provs = (byte**)_block;
            var provinces = _block + 0x100;
            var geos = _block + 0x800;
            var edges = _block + 0x1000;
            _regions = _block + 0x1800;
            _access = _block + 0x1900;
            _context = _block + 0x1A00;
            _distances = _block + 0x1B00;
            *(int*)(_regions + 0x58) = 0;                  // a region a fleet may enter
            *(int*)(_regions + 0x60 + 0x58) = 1;           // one closed to it
            *(int*)(_regions + 0xC0 + 0x58) = 2;           // another it may enter
            _access[1] = 2;
            *(byte**)(_block + 0x1C00 + 0xB0) = _access;   // the naval manager's table of accesses
            *(byte**)_context = _block + 0x1C00;
            *(int*)(_distances + 0x40) = 1000;
            int[] x = [10, 10, 90, 30, 990, 990], y = [10, 10, 10, 20, 10, 10];
            for (var i = 0; i < 6; i++)
            {
                var province = provinces + i * 0x100;
                var geo = geos + i * 0x100;
                Provs[i] = province;
                *(int*)(province + 0xA4) = i;
                *(byte**)(province + 0xB8) = geo;
                *(byte**)(province + 0xC8) = _regions + (i == 3 ? 0x60 : 0);
                *(byte**)(geo + 0x70) = edges + i * 4 * 0x30;
                *(int*)(geo + 0xB8) = x[i];
                *(int*)(geo + 0xBC) = y[i];
            }
            geos[0xD2] = 1;
            geos[5 * 0x100 + 0xD2] = 1;
            *(int*)(geos + 0xC8) = 1;                     // land 0's port lies on sea 1
            *(int*)(geos + 5 * 0x100 + 0xC8) = 4;         // land 5's on sea 4
            _closed = (nint)_canal;
            Link(0, 0, 1, 150000, 0);
            Link(1, 0, 2, 100000, (nint)_canal);
            Link(1, 1, 3, 100000, 0);
            Link(1, 2, 4, 250000, 0);
            Link(4, 0, 5, 100000, 0);
            _path = [];
        }

        /// <summary>Adds an edge from a province to another: the canal on it, and the distance in the game's fixed point.</summary>
        internal void Link(int from, int slot, int to, long distance, nint canal)
        {
            Put(from, slot, to, distance, canal);
            (*(int*)(*(byte**)(Provs[from] + 0xB8) + 0x7C))++;
        }

        /// <summary>Changes the edge in the slot, leaving the province's count of edges as it is.</summary>
        internal void Put(int from, int slot, int to, long distance, nint canal)
        {
            var edge = *(byte**)(*(nint*)(Provs[from] + 0xB8) + 0x70) + slot * 0x30L;
            *(nint*)edge = canal;
            *(int*)(edge + 8) = to;
            *(long*)(edge + 0x18) = distance;
        }

        /// <summary>Puts a province in the region with the id: 0 open, 1 closed, 2 open.</summary>
        internal void In(int province, int region) => *(byte**)(Provs[province] + 0xC8) = _regions + region * 0x60;

        /// <summary>The fleet's access to a region: 0 open, 1 yellow, 2 closed.</summary>
        internal void Access(int region, byte value) => _access[region] = value;

        /// <summary>
        /// The map as a search reads it, with the port manager's set holding province 5. With a mask of -1 the set is not
        /// used and the game's own port lookup is asked instead, so a search and a remembered path can be told apart.
        /// </summary>
        internal Pathfind.NavalMap Map(long mask)
        {
            var set = _block + 0x2000;                     // 32 zeroed buckets: a province not put in has no port there
            var bucket = set + (15 & (int)Hash(5)) * 0x18;
            bucket[4] = 1;
            *(int*)(bucket + 8) = 5;
            *(long*)(bucket + 0x10) = 1;
            return new Pathfind.NavalMap { Provs = Provs, Count = 6, Distances = _distances, Ports = set, PortMask = mask, PortsEnd = set + 32 * 0x18 };
        }

        /// <summary>The search's context: whether regions are checked and whether yellow ones are avoided too.</summary>
        internal byte* Ctx(bool regions, bool yellow = false)
        {
            _context[0x18] = regions ? (byte)1 : (byte)0;
            _context[0x19] = yellow ? (byte)1 : (byte)0;
            return _context;
        }

        public void Dispose()
        {
            NativeMemory.Free(_block);
            NativeMemory.Free(_canal);
        }
    }

    private static uint Hash(int id)
    {
        var h = (uint)id;
        h = (h ^ h >> 16) * 0x45D9F3B;
        h = (h ^ h >> 16) * 0x45D9F3B;
        return h ^ h >> 16;
    }

    [Fact]
    public void TheNavalSearchFindsTheWayRoundAClosedCanalAndAClosedRegion()
    {
        using var sea = new Sea();
        var map = sea.Map(-1);
        var calls = new Pathfind.NavalCalls(&CanalOk, &HasPort, &NavalReconstruct);
        for (var run = 0; run < 3; run++)
        {
            _path!.Clear();
            Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 1, 2, calls));
            Assert.Equal(new[] { 0, 1, 4, 5 }, _path);
        }
        // The canal open: 2 is a way to nowhere, so 4 is still the way to 5.
        _closed = 0;
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 3, 2, calls));
        Assert.Equal(new[] { 0, 1, 4, 5 }, _path);
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 1, 2, 0, 3, 2, calls));
        Assert.Equal(new[] { 1, 2 }, _path);
        // The region closed to the fleet is not entered, canal or not.
        _path!.Clear();
        Assert.False(Pathfind.Naval(map, sea.Ctx(true), 1, 3, 0, 3, 2, calls));
        Assert.Empty(_path);
    }

    [Fact]
    public void ATraverseRefusesLandToLandAClosedCanalAndAClosedRegion()
    {
        using var sea = new Sea();
        var p = sea.Provs;
        var ctx = sea.Ctx(true);
        var calls = new Pathfind.NavalCalls(&CanalOk, &HasPort, &NavalReconstruct);
        Assert.Equal((byte)1, Pathfind.Traverse((nint)p[0], (nint)p[1], (nint)ctx, calls)); // land to its port
        Assert.Equal((byte)0, Pathfind.Traverse((nint)p[0], (nint)p[4], (nint)ctx, calls)); // land to a sea that is not its port
        Assert.Equal((byte)0, Pathfind.Traverse((nint)p[0], (nint)p[5], (nint)ctx, calls)); // land to land
        Assert.Equal((byte)0, Pathfind.Traverse((nint)p[1], (nint)p[2], (nint)ctx, calls)); // the canal is closed
        Assert.Equal((byte)0, Pathfind.Traverse((nint)p[1], (nint)p[3], (nint)ctx, calls)); // the region is closed
        Assert.Equal((byte)1, Pathfind.Traverse((nint)p[1], (nint)p[4], (nint)ctx, calls));
        Assert.Equal((byte)1, Pathfind.Traverse((nint)p[4], (nint)p[5], (nint)ctx, calls)); // land at a port
        ctx[0x18] = 0;
        Assert.Equal((byte)1, Pathfind.Traverse((nint)p[1], (nint)p[3], (nint)ctx, calls)); // no region is checked
        sea.Access(1, 1);
        Assert.Equal((byte)1, Pathfind.Traverse((nint)p[1], (nint)p[3], (nint)sea.Ctx(true), calls)); // a yellow one, yellow allowed
        Assert.Equal((byte)0, Pathfind.Traverse((nint)p[1], (nint)p[3], (nint)sea.Ctx(true, true), calls)); // a yellow one, yellow avoided
    }

    [Fact]
    public void AWayThroughAClosedRegionIsRefusedWithoutASearch()
    {
        using var sea = new Sea();
        var map = sea.Map(-1);
        var calls = new Pathfind.NavalCalls(&CanalOk, &HasPort, &NavalReconstruct);
        // The only sea route from 1 to 4 now leads over 2, whose region is closed to the fleet. Another game world than the
        // other tests': the graph is taken over on the first search, not kept from them.
        sea.In(2, 1);
        sea.In(4, 2);
        sea.Put(1, 2, 99, 250000, 0);                     // the direct edge 1 → 4 leads nowhere now
        sea.Link(2, 0, 4, 100000, 0);
        _closed = 0;
        _asks = 0;
        _path = [];
        Assert.False(Pathfind.Naval(map, sea.Ctx(true), 1, 4, 0, 1, 5, calls));
        Assert.Empty(_path);
        sea.Access(1, 0);
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 1, 4, 0, 1, 5, calls)); // the region open: the way is over 2
        Assert.Equal(new[] { 1, 2, 4 }, _path);
        Assert.Equal(0, _asks); // sea to sea: no port is asked about
    }

    [Fact]
    public void APathFoundThisHourIsTakenAgainAndSearchedForAgainNextHour()
    {
        using var sea = new Sea();
        var map = sea.Map(-1);
        var calls = new Pathfind.NavalCalls(&CanalOk, &HasPort, &NavalReconstruct);
        var searches = Pathfind.Searches;
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 7, 2, calls));
        Assert.Equal(new[] { 0, 1, 4, 5 }, _path);
        Assert.Equal(searches + 1, Pathfind.Searches);
        // The same hour: the goal is still asked about (twice: itself and the path's last land), then the path is taken again without a search.
        _asks = 0;
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 7, 2, calls));
        Assert.Equal(new[] { 0, 1, 4, 5 }, _path);
        Assert.Equal(searches + 1, Pathfind.Searches);
        Assert.Equal(2, _asks);
        // A new hour: searched for again.
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 8, 2, calls));
        Assert.Equal(new[] { 0, 1, 4, 5 }, _path);
        Assert.Equal(searches + 2, Pathfind.Searches);
        // Another game world: the map is taken over, and searched for again.
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 8, 4, calls));
        Assert.Equal(searches + 3, Pathfind.Searches);
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 8, 4, calls));
        Assert.Equal(searches + 3, Pathfind.Searches);
    }

    [Fact]
    public void WithoutTheRefusalsWhatCannotBeReachedIsSearchedFor()
    {
        using var sea = new Sea();
        sea.Put(1, 2, 99, 250000, 0);                     // the edge 1 → 4 leads nowhere: 4 and 5 are other waters
        var map = sea.Map(-1);
        var calls = new Pathfind.NavalCalls(&CanalOk, &HasPort, &NavalReconstruct);
        var searches = Pathfind.Searches;
        // Another game world than the other tests': the graph is taken over, not kept from them.
        Assert.False(Pathfind.Naval(map, sea.Ctx(true), 1, 5, 0, 1, 3, calls));
        Assert.False(Pathfind.Naval(map, sea.Ctx(true), 1, 3, 0, 1, 3, calls)); // a goal in a region closed to the fleet
        Assert.Equal(searches, Pathfind.Searches); // both refused without a search
        Assert.False(Pathfind.Naval(map, sea.Ctx(true), 1, 5, 0, 1, 3, calls, refusals: false));
        Assert.Equal(searches + 1, Pathfind.Searches); // other waters: searched for and not found
        Assert.False(Pathfind.Naval(map, sea.Ctx(true), 1, 3, 0, 1, 3, calls, memory: false));
        Assert.Equal(searches + 1, Pathfind.Searches); // the closed region is still looked at before the search
        Assert.False(Pathfind.Naval(map, sea.Ctx(true), 1, 3, 0, 1, 3, calls, refusals: false, memory: false));
        Assert.Equal(searches + 2, Pathfind.Searches); // searched for, and not found all the same
    }

    [Fact]
    public void WithoutTheMemoryNothingIsTakenAgainAndNoRegionIsLookedAtBeforeTheSearch()
    {
        using var sea = new Sea();
        var map = sea.Map(-1);
        var calls = new Pathfind.NavalCalls(&CanalOk, &HasPort, &NavalReconstruct);
        var searches = Pathfind.Searches;
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 11, 2, calls, memory: false));
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 11, 2, calls, memory: false));
        Assert.Equal(searches + 2, Pathfind.Searches); // the same hour: searched for again all the same
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 11, 2, calls));
        Assert.True(Pathfind.Naval(map, sea.Ctx(true), 0, 5, 0, 11, 2, calls));
        Assert.Equal(searches + 3, Pathfind.Searches); // with the memory the second is taken again
        using var cut = new Sea();
        cut.In(2, 1);
        cut.In(4, 2);
        cut.Put(1, 2, 99, 250000, 0);                    // the only sea route from 1 to 4 leads over 2, in a closed region
        cut.Link(2, 0, 4, 100000, 0);
        map = cut.Map(-1);
        Assert.False(Pathfind.Naval(map, cut.Ctx(true), 1, 4, 0, 11, 6, calls, memory: false));
        Assert.Equal(searches + 4, Pathfind.Searches); // found by the search, not before it
    }

    [Fact]
    public void ThePortSetIsReadAsTheGameReadsIt()
    {
        using var sea = new Sea();
        var map = sea.Map(15);
        Assert.True(Pathfind.Port(map.Ports, 15, map.PortsEnd, 5));
        Assert.False(Pathfind.Port(map.Ports, 15, map.PortsEnd, 4));
        Assert.False(Pathfind.Port(map.Ports, -1, map.PortsEnd, 5));
        Assert.False(Pathfind.Port(null, 15, null, 5));
    }

    /// <summary>
    /// States on two lands in one zeroed block: 1 to 5 in a line, 6 and 7 on their own. The tables of the passes check: two
    /// countries (tags 3 and 4) and an owner (tag 5) the second is at war with or not.
    /// </summary>
    private sealed class Land : IDisposable
    {
        private readonly byte* _block = (byte*)NativeMemory.AllocZeroed(0x8000);
        internal readonly byte** States;
        private readonly byte* _starts, _ctx;

        internal Land()
        {
            var p = _block;
            States = (byte**)p;
            _starts = p + 0x100;
            var startList = (byte**)(p + 0x110);
            var states = p + 0x200;
            var definitions = p + 0x1000;
            *(int*)(p + 0x2000 + 0x40) = 1000;            // the map's width
            var tagToIndex = (int*)(p + 0x2100);
            tagToIndex[3] = 0;
            tagToIndex[4] = 1;
            tagToIndex[5] = 2;
            var countries = (byte**)(p + 0x2200);
            countries[0] = p + 0x3000;
            countries[1] = p + 0x4000;
            *(nint*)(countries[0] + 0xF88) = (nint)(p + 0x5000);
            *(nint*)(countries[1] + 0xF88) = (nint)(p + 0x5080);
            var relations0 = (byte**)(p + 0x5100);       // the first country's relations, by the other's index
            var relations1 = (byte**)(p + 0x5180);
            *(nint*)(p + 0x5008) = (nint)relations0;
            *(nint*)(p + 0x5088) = (nint)relations1;
            relations0[2] = p + 0x5300;                    // its relation to the owner
            relations1[2] = p + 0x5400;
            *(byte**)(relations1[2] + 0x2E8) = p + 0x5500; // the second's war with the owner
            p[0x5549] = 1;                                // ...not one that keeps a fleet out
            _ctx = p + 0x5700;
            *(uint*)(_ctx + 0x30) = 3;                     // the two countries asking
            *(uint*)(_ctx + 0x34) = 4;
            *(byte***)_starts = startList;
            for (var i = 1; i <= 7; i++)
            {
                var state = states + i * 0x100;
                var definition = definitions + i * 0x180;
                States[i] = state;
                *(int*)(state + 0x58) = i;
                *(byte**)(state + 0x30) = definition;
                *(int*)(definition + 0x148) = i;
                *(int**)(definition + 0x110) = (int*)(definition + 0x120);
            }
            Link(1, 2);
            Link(2, 1, 3);
            Link(3, 2, 4);
            Link(4, 3, 5);
            Link(5, 4);
            Link(6, 7);
            Link(7, 6);
            _path = [];
        }

        private void Link(int from, params int[] to)
        {
            var definition = *(byte**)(States[from] + 0x30);
            for (var i = 0; i < to.Length; i++) *(int*)(definition + 0x120 + 4 * i) = to[i];
            *(int*)(definition + 0x11C) = to.Length;
        }

        /// <summary>Every state belongs to the tag.</summary>
        internal void OwnedBy(uint tag)
        {
            for (var i = 1; i <= 7; i++) *(uint*)(States[i] + 0xCC) = tag;
        }

        /// <summary>Whether the byte at 0x49 of the second country's war with the owner says the fleet is kept out.</summary>
        internal void KeptOut(bool kept) => _block[0x5549] = kept ? (byte)0 : (byte)1;

        /// <summary>The search's starting states.</summary>
        internal nint Starts(params int[] ids)
        {
            var list = *(byte***)_starts;
            for (var i = 0; i < ids.Length; i++) list[i] = States[ids[i]];
            *(int*)(_starts + 0x0C) = ids.Length;
            return (nint)_starts;
        }

        /// <summary>What the search reads of the game: the states, the map's width and the country tables.</summary>
        internal Pathfind.StateWorld World() => new()
        {
            States = States, Count = 8, Distances = _block + 0x2000, TagToIndex = (int*)(_block + 0x2100), Countries = (byte**)(_block + 0x2200),
        };

        /// <summary>The passes check's context: the two countries asking.</summary>
        internal nint Ctx() => (nint)_ctx;

        public void Dispose() => NativeMemory.Free(_block);
    }

    private const nint NoContext = 0;
    private static nint AskedCheck => (nint)(delegate* unmanaged<nint, nint, nint, byte>)&Asked;

    [Fact]
    public void TheStateSearchFindsTheWayFromItsStartsAsFarAsItMayGo()
    {
        using var land = new Land();
        var w = land.World();
        var target = (nint)land.States[5];
        _asks = 0;
        Assert.True(Pathfind.State(ref w, land.Starts(1), 1, target, 1, 8, 0, NoContext, AskedCheck, 2, &StateReconstruct));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, _path);
        Assert.Equal(4, _asks); // without a context the game's own check is asked for every step
        _path!.Clear();
        Assert.False(Pathfind.State(ref w, land.Starts(1), 1, target, 1, 8, 2, NoContext, AskedCheck, 2, &StateReconstruct)); // two steps deep at most
        Assert.Empty(_path);
        Assert.False(Pathfind.State(ref w, land.Starts(6), 1, target, 1, 8, 0, NoContext, AskedCheck, 2, &StateReconstruct)); // other land: not started
        Assert.Empty(_path);
        Assert.True(Pathfind.State(ref w, land.Starts(6, 4), 2, target, 1, 8, 0, NoContext, AskedCheck, 2, &StateReconstruct));
        Assert.Equal(new[] { 4, 5 }, _path);
        Assert.True(Pathfind.State(ref w, land.Starts(5), 1, target, 1, 8, 0, NoContext, AskedCheck, 2, &StateReconstruct));
        Assert.Equal(new[] { 5 }, _path);
        Assert.False(Pathfind.State(ref w, land.Starts(6, 7), 2, target, 1, 8, 0, NoContext, AskedCheck, 2, &StateReconstruct)); // nothing on the target's land
        Assert.False(Pathfind.State(ref w, land.Starts(), 0, target, 1, 8, 0, NoContext, AskedCheck, 2, &StateReconstruct));
        // Without an out path the way is found and nothing is written.
        Assert.True(Pathfind.State(ref w, land.Starts(1), 1, target, NoContext, 8, 0, NoContext, AskedCheck, 2, &StateReconstruct));
        Assert.Equal(new[] { 5 }, _path);
    }

    [Fact]
    public void TheStateSearchMakesThePassesCheckItselfAndRefusesAWar()
    {
        using var land = new Land();
        var w = land.World();
        w.Passes = (nint)land.States;                     // where the game's own check is: the search makes it itself
        var ctx = land.Ctx();
        var target = (nint)land.States[5];
        land.OwnedBy(5);
        land.KeptOut(false);
        _asks = 0;
        Assert.True(Pathfind.State(ref w, land.Starts(1), 1, target, 1, 8, 0, ctx, w.Passes, 2, &StateReconstruct));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, _path);
        Assert.Equal(0, _asks); // the check was not called once: each country's answer was kept for the search
        land.KeptOut(true);
        _path!.Clear();
        Assert.False(Pathfind.State(ref w, land.Starts(1), 1, target, 1, 8, 0, ctx, w.Passes, 2, &StateReconstruct)); // at war with the owner
        Assert.Empty(_path);
        land.OwnedBy(3);                                   // the owner is one of the two asking
        Assert.True(Pathfind.State(ref w, land.Starts(1), 1, target, 1, 8, 0, ctx, w.Passes, 2, &StateReconstruct));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, _path);
    }

    [Fact]
    public void WithoutTheRefusalsTheStateSearchAsksTheGamesOwnCheckForEveryStep()
    {
        using var land = new Land();
        var w = land.World();
        var target = (nint)land.States[5];
        _asks = 0;
        Assert.True(Pathfind.State(ref w, land.Starts(1), 1, target, 1, 8, 0, land.Ctx(), AskedCheck, 2, &StateReconstruct, refusals: false));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, _path);
        Assert.Equal(4, _asks); // a context there, but the game's own check is asked for every step
        Assert.False(Pathfind.State(ref w, land.Starts(6), 1, target, 1, 8, 0, land.Ctx(), AskedCheck, 2, &StateReconstruct, refusals: false)); // other land: searched for
        Assert.Equal(5, _asks);
    }

    [Fact]
    public void ThePassesCheckAnswersAsTheGameDoes()
    {
        using var land = new Land();
        var w = land.World();
        var ctx = (byte*)land.Ctx();
        land.OwnedBy(5);
        land.KeptOut(false);
        Assert.Equal((byte)1, Pathfind.Passes((byte*)land.States[5], ctx, w.TagToIndex, w.Countries));
        land.KeptOut(true);
        Assert.Equal((byte)0, Pathfind.Passes((byte*)land.States[5], ctx, w.TagToIndex, w.Countries)); // at war with the owner
        land.OwnedBy(3);
        Assert.Equal((byte)1, Pathfind.Passes((byte*)land.States[5], ctx, w.TagToIndex, w.Countries)); // the owner is one of the two asking
        land.OwnedBy(0);
        Assert.Equal((byte)0, Pathfind.Passes((byte*)land.States[5], ctx, w.TagToIndex, w.Countries)); // no owner: no relation to go by
    }

    [Fact]
    public void TheHelpersAreWhereTheInstalledGameCallsThem()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var (navalBegin, navalEnd) = image.Function(image.FindAll(Performance.Signatures.NavalPath)[0]);
        var (distances, reconstruct, traverse) = Pathfind.ReadNaval(navalBegin, navalEnd);
        Assert.True(image.InCode(reconstruct, 1));
        Assert.True(image.InCode(traverse, 1));
        Assert.True(image.InData(distances, 8));
        var (traverseBegin, traverseEnd) = image.Function(traverse);
        var (canalOk, hasPort) = Pathfind.ReadTraverse(traverseBegin, traverseEnd);
        Assert.True(image.InCode(canalOk, 1));
        Assert.True(image.InCode(hasPort, 1));
        var (stateBegin, stateEnd) = image.Function(image.FindAll(Performance.Signatures.StatePath)[0]);
        var (stateReconstruct, seaDistances) = Pathfind.ReadState(stateBegin, stateEnd);
        Assert.True(image.InCode(stateReconstruct, 1));
        Assert.Equal(distances, seaDistances); // both pathfinders take the map's width from the same global
    }
}
