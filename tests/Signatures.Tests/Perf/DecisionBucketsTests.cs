using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A decision category's alert on made-up decisions: the update asks the game's question only for the category's own
/// decisions, in the manager's order, and ends with the icon as the game's own loop over every decision ends; the
/// index is used again only while the manager's decisions are exactly what it was made from. Also where the installed
/// game keeps what the update reads, and the hook's shape against native stubs.
/// </summary>
[Collection("Patches")] // with every other class that hooks through Patches: they share its bookkeeping
public unsafe class DecisionBucketsTests
{
    private const int CategoryAt = 0xAA0, DecisionBytes = 0xAA8;



    /// <summary>A made-up world: decisions with categories, the manager's array of them, the player's state, a category widget and its icon.</summary>
    private sealed class World : IDisposable
    {
        private readonly List<IntPtr> _blocks = [];
        internal readonly byte* Decisions;
        internal readonly nint* Array;
        internal readonly int Count;
        internal readonly byte* State, Slot, Log, CategoryData, Icon, Vtable, Manager;
        internal readonly nint[] Categories;
        internal readonly List<(nint Decision, nint Category, nint Manager)> Asked = [];
        internal nint Country;
        internal int Asks;

        internal World(Random random, int count, int categories)
        {
            Count = count;
            Decisions = Block(DecisionBytes * count);
            Array = (nint*)Block(sizeof(nint) * count);
            Categories = new nint[categories];
            for (var k = 0; k < categories; k++) Categories[k] = (nint)Block(0x10);
            for (var i = 0; i < count; i++)
            {
                var decision = Decisions + DecisionBytes * i;
                *(nint*)(decision + CategoryAt) = Categories[random.Next(categories)];
                decision[0] = (byte)random.Next(2);
                Array[i] = (nint)decision;
            }
            Manager = Block(0x60);
            *(nint*)(Manager + 0x38) = (nint)Array;
            *(int*)(Manager + 0x44) = count;
            State = Block(0x600);
            *(int*)(State + 0x520) = random.Next(2) * 3 - 1; // the player's tag is at 0x520 or 0x524
            Slot = Block(8);
            *(nint*)Slot = (nint)State;
            Log = Block(8);
            Country = (nint)Block(0x20);
            CategoryData = Block(0xD10);
            Icon = Block(0x80);
            Vtable = Block(0x250);
            *(nint*)Icon = (nint)Vtable;
            // The icon's virtuals, as native stubs writing a byte each: hidden asks [rcx+78h], the other two set [rcx+76h] and [rcx+77h].
            *(nint*)(Vtable + 0x78) = Kernel.Executable([0xC6, 0x41, 0x76, 0x01, 0xC3]);
            *(nint*)(Vtable + 0x80) = Kernel.Executable([0xC6, 0x41, 0x77, 0x01, 0xC3]);
            *(nint*)(Vtable + 0x248) = Kernel.Executable([0x8A, 0x41, 0x78, 0xC3]);
        }

        internal DecisionBuckets.Game Game() => new((nint)Log, (nint)Slot, _ => Country, _ => (nint)Manager, Ask, CategoryAt);

        /// <summary>The game's question, as its code has it: another category is "no" at once; then whether the decision can be taken (its first byte).</summary>
        private byte Ask(nint decision, nint category, nint manager)
        {
            Asks++;
            Asked.Add((decision, category, manager));
            return *(nint*)(decision + CategoryAt) != category ? (byte)0 : *(byte*)decision;
        }

        /// <summary>A category widget wanting <paramref name="category"/>, with its data's two bytes as given.</summary>
        internal byte* Widget(nint category, bool flag38 = false, bool alert = false)
        {
            var widget = Block(0x700);
            *(nint*)(widget + 0x600) = (nint)CategoryData;
            *(nint*)(widget + 0x608) = category;
            CategoryData[0x38] = flag38 ? (byte)1 : (byte)0;
            CategoryData[0xD08] = alert ? (byte)1 : (byte)0;
            return widget;
        }

        private byte* Block(int size)
        {
            var block = (byte*)NativeMemory.AllocZeroed((nuint)size);
            _blocks.Add((nint)block);
            return block;
        }

        public void Dispose()
        {
            foreach (var block in _blocks) NativeMemory.Free((void*)block);
        }
    }

    /// <summary>What the game's own loop ends with, on paper: the icon's flag byte, which virtuals ran, the decisions asked and the last of them.</summary>
    private static (int, bool, bool) Model(World world, nint category, bool hit38, bool alert)
    {
        var found = false;
        for (var i = 0; i < world.Count && !found; i++)
        {
            var decision = world.Array[i];
            found = *(nint*)(decision + CategoryAt) == category && *(byte*)decision != 0;
        }
        return hit38 && alert ? Outcome(true, false) : Outcome(alert, found); // both bytes set: lit before any decision is asked
    }

    private static (int Flag, bool Lit, bool Cleared) Outcome(bool alert, bool found) =>
        found ? (0, false, true) : alert ? (0x10, true, false) : (0, false, false);

    [Theory]
    [InlineData(40, 3, 1)]
    [InlineData(200, 8, 2)]
    [InlineData(60, 5, 3)]
    [InlineData(1, 1, 4)]
    public void TheUpdateAsksOnlyTheCategorysDecisionsAsTheGameDoes(int count, int categories, int seed)
    {
        var random = new Random(seed);
        using var world = new World(random, count, categories);
        DecisionBuckets.Forget();
        foreach (var wanted in world.Categories.Append((nint)0x1234)) // a category without decisions too
        foreach (var (hit38, alert) in new[] { (false, false), (false, true), (true, false), (true, true) })
        {
            var widget = world.Widget(wanted, hit38, alert);
            world.Asked.Clear();
            world.Icon[0x75] = 0;
            world.Icon[0x76] = world.Icon[0x77] = 0;
            DecisionBuckets.Update((_, _) => throw new Exception("the game's own code ran"), world.Game(), (nint)widget, (nint)world.Icon);

            var (flag, lit, cleared) = Model(world, wanted, hit38, alert);
            Assert.Equal(flag, world.Icon[0x75]);
            Assert.Equal(lit ? 1 : 0, world.Icon[0x77]);
            Assert.Equal(cleared ? 1 : 0, world.Icon[0x76]);
            // Only the category's own decisions were asked, in the manager's order, each with the category and the manager, up to the one that can be taken.
            var own = Enumerable.Range(0, world.Count).Where(i => *(nint*)(world.Array[i] + CategoryAt) == wanted).Select(i => (nint)world.Array[i]).ToList();
            var firstTaken = own.FindIndex(d => *(byte*)d != 0);
            if (firstTaken >= 0) own = own[..(firstTaken + 1)];
            if (hit38 && alert) own = []; // lit before the decisions are reached
            Assert.Equal(own, world.Asked.Select(a => a.Decision));
            Assert.All(world.Asked, a => Assert.Equal((wanted, (nint)world.Manager), (a.Category, a.Manager)));
        }
    }

    [Fact]
    public void AHiddenIconOrTheLogLeavesTheGameSCode()
    {
        using var world = new World(new Random(1), 20, 2);
        var widget = world.Widget(world.Categories[0]);
        // The icon's virtual at 0x248 says hidden: nothing else is done.
        world.Icon[0x78] = 1;
        DecisionBuckets.Update((_, _) => throw new Exception("the game's own code ran"), world.Game(), (nint)widget, (nint)world.Icon);
        Assert.Equal(0, world.Asks);
        Assert.Equal(0, world.Icon[0x75]);
        // The game's log on: the game's own code runs, decisions unasked.
        world.Icon[0x78] = 0;
        world.Log[0] = 1;
        var ran = 0;
        DecisionBuckets.Update((_, _) => ran++, world.Game(), (nint)widget, (nint)world.Icon);
        Assert.Equal(1, ran);
        Assert.Equal(0, world.Asks);
        // No player country: the game's own code runs.
        world.Log[0] = 0;
        world.Country = 0;
        DecisionBuckets.Update((_, _) => ran++, world.Game(), (nint)widget, (nint)world.Icon);
        Assert.Equal(2, ran);
        Assert.Equal(0, world.Asks);
    }

    [Fact]
    public void TheIndexIsUsedAgainOnlyWhileTheDecisionsAreWhatItWasMadeFrom()
    {
        // Four made-up decisions, each a word holding its category where the index reads it.
        var words = (nint*)NativeMemory.Alloc(4u * (nuint)sizeof(nint));
        try
        {
            var decisions = new nint[4];
            for (var i = 0; i < 4; i++) decisions[i] = (nint)(words + i);
            fixed (nint* pointer = decisions)
            {
                var buckets = new DecisionBuckets.Buckets(1, decisions, 2, 7, 0);
                Assert.True(buckets.Holds(1, pointer, 4, 2, 7));
                Assert.False(buckets.Holds(2, pointer, 4, 2, 7)); // another manager
                Assert.False(buckets.Holds(1, pointer, 4, 3, 7)); // another game state
                Assert.False(buckets.Holds(1, pointer, 4, 2, 9)); // a manager rebuilt, cleared or destroyed since
                Assert.False(buckets.Holds(1, pointer, 3, 2, 7)); // another count
                var moved = new nint[] { decisions[0], (nint)(words + 3), decisions[2], decisions[3] };
                fixed (nint* other = moved) Assert.False(buckets.Holds(1, other, 4, 2, 7)); // a decision changed in the middle
            }
        }
        finally { NativeMemory.Free(words); }
        // The chains: each category's decisions in order, and nothing for a category without decisions.
        using var world = new World(new Random(5), 30, 3);
        var index = new DecisionBuckets.Buckets((nint)world.Manager, new ReadOnlySpan<nint>(world.Array, world.Count), (nint)world.State, 1, CategoryAt);
        foreach (var category in world.Categories)
        {
            var expected = Enumerable.Range(0, world.Count).Where(i => *(nint*)(world.Array[i] + CategoryAt) == category).ToList();
            var got = new List<int>();
            for (var i = index.First(category); i >= 0; i = index.Next[i]) got.Add(i);
            Assert.Equal(expected, got);
        }
        Assert.Equal(-1, index.First(0x1234));
    }

    [Fact]
    public void WhatTheUpdateReadsIsWhereTheInstalledGameHasIt()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = image.FindAll(Performance.Signatures.DecisionAlert)[0];
        var places = DecisionBuckets.Read(at);
        Assert.True(image.InCode(places.CountryOf, 0x10));
        Assert.True(image.InCode(places.ManagerOf, 0x10));
        Assert.True(image.InCode(places.Check, 0xC0));
        Assert.True(image.InData(places.Log, 1));
        Assert.True(image.InData(places.GameState, 8));
        Assert.Equal(0xAA0, places.CategoryAt);
        Assert.Equal("488B81900F0000C3", Convert.ToHexString(new ReadOnlySpan<byte>((void*)places.ManagerOf, 8))); // mov rax,[rcx+0F90h]; ret
        Assert.Equal(image.FindAll(Performance.Signatures.DecisionRebuild)[0], image.Function(image.FindAll(Performance.Signatures.DecisionRebuild)[0]).Begin);
        Assert.Equal(image.FindAll(Performance.Signatures.DecisionClear)[0], image.Function(image.FindAll(Performance.Signatures.DecisionClear)[0]).Begin);
        Assert.Equal(image.FindAll(Performance.Signatures.DecisionDtor)[0], image.Function(image.FindAll(Performance.Signatures.DecisionDtor)[0]).Begin);
    }

    [Fact]
    public void TheAlertHookTakesItsTwoArgumentsFromNativeCode()
    {
        using var world = new World(new Random(7), 12, 2);
        var wanted = world.Categories[0];
        var widget = world.Widget(wanted);
        var stub = Kernel.Executable([0xC3]);
        var previous = Patches.Owner;
        Patches.Owner = "decision buckets test";
        try
        {
            var hook = Patches.Hook<DecisionBuckets.AlertFn>(stub, (category, icon) => DecisionBuckets.Update((_, _) => { }, world.Game(), category, icon));
            ((delegate* unmanaged<nint, nint, void>)stub)((nint)widget, (nint)world.Icon);
            hook.Disable();
        }
        finally
        {
            Patches.Revert("decision buckets test");
            Patches.Owner = previous;
        }
        Assert.Equal(Outcome(false, Enumerable.Range(0, world.Count).Select(i => world.Array[i]).Any(d => *(nint*)(d + CategoryAt) == wanted && *(byte*)d != 0)), (world.Icon[0x75], world.Icon[0x77] == 1, world.Icon[0x76] == 1));
    }
}
