using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The naval supply connection on paper: the decision from its inputs, the game's six functions replaced by fixed answers.</summary>
public unsafe class NavalSupplyAdjTests
{
    private const int Valid = 0xA8, Zone = 0xE8;
    private static byte* _edge, _navy;
    private static byte _passItem, _passObject, _rule, _seaItem;
    private static int _seaZone;

    [UnmanagedCallersOnly] private static byte* Edge(byte* from, byte* to) => _edge;
    [UnmanagedCallersOnly] private static byte PassItem(byte* item, byte* tag) => _passItem;
    [UnmanagedCallersOnly] private static byte* Navy(byte* country) => _navy;
    [UnmanagedCallersOnly] private static int SeaZone(byte* zone, byte* tag) => _seaZone;
    [UnmanagedCallersOnly] private static byte SeaItem(byte* zone, byte* tag, void* item) => _seaItem;
    [UnmanagedCallersOnly] private static byte Rule(byte* context, byte* rule, byte flag) => _rule;
    [UnmanagedCallersOnly] private static byte PassObject(byte* obj, byte* context) => _passObject;

    private static NavalSupplyAdj.Helpers _helpers = new() { Edge = &Edge, PassItem = &PassItem, StrategicNavy = &Navy, SeaZone = &SeaZone, SeaItem = &SeaItem, Rule = &Rule, PassObject = &PassObject };

    /// <summary>
    /// Two provinces (ids 2 and 3, a naval value of 1, no sea zone), a context of the tag 1, an edge that passes
    /// (bit 1 set, no items and no rules), the tag table (the tag 1 is the country 0), the country array and a navy
    /// whose states (at +0xB0) the tests set. The helpers answer nothing unless a test says so.
    /// </summary>
    private struct World
    {
        internal byte* From, To, Context, Edge, States;
        internal uint* Table;
        internal byte** Countries;

        internal static World Make()
        {
            var world = new World();
            world.From = (byte*)NativeMemory.AllocZeroed(0x100);
            world.To = (byte*)NativeMemory.AllocZeroed(0x100);
            *(long*)(world.From + Valid) = 1; *(long*)(world.To + Valid) = 1;
            *(int*)(world.From + 0x58) = 2; *(int*)(world.To + 0x58) = 3;
            world.Context = (byte*)NativeMemory.AllocZeroed(0x70);
            *(uint*)(world.Context + 8) = 1;
            world.Edge = (byte*)NativeMemory.AllocZeroed(0x60);
            world.Edge[0] = 2;
            var items = (byte**)NativeMemory.AllocZeroed((nuint)sizeof(byte*));
            *(byte***)(world.Edge + 0x40) = items;                                     // the edge's one item, which passes the tag
            *(int*)(world.Edge + 0x4C) = 1;
            _edge = world.Edge;
            var navy = (byte*)NativeMemory.AllocZeroed(0xB8);
            world.States = (byte*)NativeMemory.AllocZeroed(8);
            *(byte**)(navy + 0xB0) = world.States;
            _navy = navy;
            _passItem = 1;
            _passObject = _rule = _seaItem = 0;
            _seaZone = 0;
            world.Table = (uint*)NativeMemory.AllocZeroed((nuint)(2 * sizeof(uint)));
            world.Countries = (byte**)NativeMemory.AllocZeroed((nuint)sizeof(byte*));
            return world;
        }

        /// <summary>A passing rule of no kind, without an object: the edge's only rule.</summary>
        internal void PassingRule() => Rules((byte*)NativeMemory.AllocZeroed(0x18));

        internal void Rules(params byte*[] rules)
        {
            var array = (byte**)NativeMemory.AllocZeroed((nuint)(rules.Length * sizeof(byte*)));
            for (var i = 0; i < rules.Length; i++) array[i] = rules[i];
            *(byte***)(Edge + 0x10) = array;
            *(int*)(Edge + 0x1C) = rules.Length;
        }
    }

    private static int Decide(in World world, byte* from, byte* to) => NavalSupplyAdj.Adjacent(from, to, world.Context, _helpers, world.Table, world.Countries, Valid, Zone);

    [Fact]
    public void WithoutAGoalOrWithOneWithoutANavalValueTheAnswerIsTwo()
    {
        var world = World.Make();
        Assert.Equal(2, Decide(world, world.From, null));
        *(long*)(world.To + Valid) = 0;
        Assert.Equal(2, Decide(world, world.From, world.To));
        Assert.Equal(2, Decide(world, null, world.To));
    }

    [Fact]
    public void FromNowhereTheNavysStateOfTheGoalDecides()
    {
        var world = World.Make();
        world.States[3] = 2; Assert.Equal(0, Decide(world, null, world.To));
        world.States[3] = 1; Assert.Equal(1, Decide(world, null, world.To));
        world.Context[0x58] = 1; Assert.Equal(0, Decide(world, null, world.To));
        world.Context[0x58] = 0; world.States[3] = 0; Assert.Equal(3, Decide(world, null, world.To));
        *(uint*)(world.Context + 8) = 0; Assert.Equal(3, Decide(world, null, world.To));  // no asking tag: three
    }

    [Fact]
    public void WithoutAnEdgeOrWithOneNotPassableTheAnswerIsZero()
    {
        var world = World.Make();
        _edge = null; Assert.Equal(0, Decide(world, world.From, world.To));
        _edge = world.Edge; world.Edge[0] = 0; Assert.Equal(0, Decide(world, world.From, world.To));
        world.Edge[0] = 4; Assert.Equal(0, Decide(world, world.From, world.To));
    }

    [Fact]
    public void TheNavysStatesAndTheContextsByteDecideBeforeTheRules()
    {
        var world = World.Make();
        world.PassingRule();
        Assert.Equal(3, Decide(world, world.From, world.To));                               // both states 0, the rule passes
        world.States[3] = 2; Assert.Equal(0, Decide(world, world.From, world.To));          // the goal's state refuses
        world.States[3] = 0; world.States[2] = 2; Assert.Equal(0, Decide(world, world.From, world.To));   // the source's too
        world.States[2] = 1; Assert.Equal(1, Decide(world, world.From, world.To));          // the source's state passes without the byte: flagged
        world.Context[0x58] = 1; Assert.Equal(0, Decide(world, world.From, world.To));      // with the byte: refused
        world.Context[0x58] = 0; world.States[2] = 0; world.States[3] = 1; Assert.Equal(1, Decide(world, world.From, world.To));   // the goal's state, the goal not the context's province
        *(byte**)(world.Context + 0x60) = world.To; Assert.Equal(3, Decide(world, world.From, world.To));   // the goal is the context's province: not flagged
    }

    [Fact]
    public void TheEdgeSItemsAndRulesDecide()
    {
        var world = World.Make();
        Assert.Equal(2, Decide(world, world.From, world.To));                               // no rule passes
        var plain = (byte*)NativeMemory.AllocZeroed(0x18);
        var kindOne = (byte*)NativeMemory.AllocZeroed(0x18);
        kindOne[0x10] = 1;
        var obj = (byte*)NativeMemory.AllocZeroed(8);
        *(byte**)kindOne = obj;                                                             // the rule's object: one that does not pass
        world.Rules(kindOne, plain);
        Assert.Equal(3, Decide(world, world.From, world.To));                               // the first rule goes on, the second passes
        world.Rules(kindOne);
        Assert.Equal(2, Decide(world, world.From, world.To));                               // alone: its rule check fails and its object does not pass
        _passObject = 1;
        Assert.Equal(3, Decide(world, world.From, world.To));                               // the object passes both contexts
        _passObject = 0; _rule = 1;
        Assert.Equal(2, Decide(world, world.From, world.To));                               // a rule check that passes goes on to the next rule, and there is none
        _rule = 0;
        world.Edge[0x58] = 1;
        Assert.Equal(3, Decide(world, world.From, world.To));                               // the edge's byte set: no rule is gone through
        world.Edge[0x58] = 0;
        world.Rules(plain);                                                                 // a rule that passes
        _passItem = 0;
        Assert.Equal(2, Decide(world, world.From, world.To));                               // the edge's item does not pass the tag
        _passItem = 1;
        Assert.Equal(3, Decide(world, world.From, world.To));
    }

    [Fact]
    public void TheSeaZonesRefuse()
    {
        var world = World.Make();
        world.PassingRule();
        var items = (byte*)NativeMemory.AllocZeroed(8);
        *(byte**)(world.Context + 0x10) = items;
        *(int*)(world.Context + 0x1C) = 1;
        var zone = (byte*)NativeMemory.AllocZeroed(8);
        *(byte**)(world.To + Zone) = zone;
        Assert.Equal(3, Decide(world, world.From, world.To));
        _seaZone = 2; Assert.Equal(0, Decide(world, world.From, world.To));
        _seaZone = 0; _seaItem = 1; Assert.Equal(0, Decide(world, world.From, world.To));
    }
}
