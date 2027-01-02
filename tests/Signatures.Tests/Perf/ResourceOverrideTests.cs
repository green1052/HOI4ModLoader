using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>A resource's override on paper: the lookup under a building's and a resource's id, and a country's resources from its items; where in the game the part reads them.</summary>
public unsafe class ResourceOverrideTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private const int TagToIndex = 0x340, Table = 0x348, Countries = 0x310;

    /// <summary>
    /// A country's list with four entries: the building 5 without pairs, the building 5 again with pairs for the
    /// resources 1 and 2, the building 7 with a pair for the resource 1, and the building 8 with a pair for the
    /// resource 1. The items name their definitions.
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x5000);
        internal readonly nint Self, Resources;
        internal readonly nint Game;

        internal World()
        {
            var m = _memory;
            Self = m; Resources = m + 0x3A00; Game = m + 0x3C00;
            // The list: its entries at +0x7A0.
            *(nint*)(m + 0x2000 + 0x7A0) = m + 0x2800; *(int*)(m + 0x2000 + 0x7AC) = 4;
            Entry(m + 0x2800, 5, 0, 0);                                               // no pairs: the building 5 is not active
            Entry(m + 0x2820, 5, m + 0x2900, 2); Pairs(m + 0x2900, (1, 30000L), (2, -700L));
            Entry(m + 0x2840, 7, m + 0x2A00, 1); Pairs(m + 0x2A00, (1, 999L));
            Entry(m + 0x2860, 8, m + 0x2B00, 1); Pairs(m + 0x2B00, (1, -500L));
            // The game state: the raw tag 1 is the country 0, whose list object is the list.
            *(nint*)(Game + TagToIndex) = m + 0x3D00; *(nint*)(Game + Countries) = m + 0x3E00; *(nint*)(m + 0x3D00 + 4) = 0; *(nint*)(m + 0x3E00) = m + 0x3000;
            *(nint*)(m + 0x3000 + 0x11F8) = m + 0x2000;
            // The items: (id, level, definition with its pairs).
            (int, short, (int, long)[])[] items =
            [
                (5, 3, [(1, 1000L), (2, 5000L)]),        // the building 5 is not active: plain
                (7, 2, [(1, 2000L), (3, 400L)]),         // active: the lookup's values are added first
                (6, 0, [(1, 100000L)]),                  // no level
                (7, 4, [(1, -1500L)]),                   // active: 999 - 1500 is not positive
                (8, 10, [(1, 400L), (1, 600L)]),         // active: -500 + 400 is not positive, -500 + 600 is
                (8, 4096, [(2, 1L << 36)]),              // active: a product past 2^45
            ];
            *(nint*)(Self + 0x38) = m + 0x100; *(int*)(Self + 0x44) = items.Length;
            for (var i = 0; i < items.Length; i++)
            {
                var item = m + 0x200 + 0x200 * i; var definition = m + 0x1000 + 0x200 * i;
                ((nint*)(m + 0x100))[i] = item;
                *(int*)(item + 8) = items[i].Item1; *(short*)(item + 0x42) = items[i].Item2; *(nint*)(item + 0x1E0) = definition;
                *(nint*)(definition + 0x1F8) = definition + 0x100; *(int*)(definition + 0x204) = items[i].Item3.Length;
                Pairs(definition + 0x100, items[i].Item3);
            }
            *(nint*)(Resources + 8) = m + 0x3B00;                                       // the sums: four resources, 16 bytes each
        }

        /// <summary>An entry of the list: the building's id, its pairs and their count at +0x14 (the flag the resources read).</summary>
        private static void Entry(nint at, int id, nint pairs, int count)
        {
            *(int*)at = id; *(nint*)(at + 8) = pairs; *(int*)(at + 0x14) = count;
        }
        private static void Pairs(nint at, params (int, long)[] pairs)
        {
            for (var i = 0; i < pairs.Length; i++) { *(int*)(at + 16L * i) = pairs[i].Item1; *(long*)(at + 16L * i + 8) = pairs[i].Item2; }
        }
        /// <summary>The country's list object.</summary>
        internal nint List => *(nint*)(*(nint*)(*(nint*)(Game + Countries)) + 0x11F8);
        /// <summary>A raw tag of the game state's table: the tag 1.</summary>
        internal nint Tag => _memory + 0x3F00;
        internal long Sum(int resource) => *(long*)(_memory + 0x3B00 + 16L * resource);
        internal void Count(int count) => *(int*)(Self + 0x44) = count;
        public void Dispose() => NativeMemory.Free((void*)_memory);
    }

    [Fact]
    public void TheLookupPassesOverAnEntryWithoutPairsAndFindsTheSecondIdInTheNextOneOfTheBuilding()
    {
        using var world = new World();
        var list = world.List;
        Assert.Equal(30000, ResourceOverride.Lookup(list, 5, 1));             // the building's first entry has no pairs
        Assert.Equal(-700, ResourceOverride.Lookup(list, 5, 2));
        Assert.Equal(0, ResourceOverride.Lookup(list, 5, 3));
        Assert.Equal(999, ResourceOverride.Lookup(list, 7, 1));
        Assert.Equal(0, ResourceOverride.Lookup(list, 7, 2));
        Assert.Equal(-500, ResourceOverride.Lookup(list, 8, 1));
        Assert.Equal(0, ResourceOverride.Lookup(list, 9, 1));
        *(int*)(list + 0x7AC) = 0;
        Assert.Equal(0, ResourceOverride.Lookup(list, 7, 1));
    }

    [Fact]
    public void TheResourcesAreTheLevelsTimesTheValuesWithTheOverridesAddedWhereTheBuildingIsActive()
    {
        using var world = new World();
        var tag = world.Tag;                                                   // the raw tag 1
        *(int*)tag = 1;
        ResourceOverride.Calc(world.Self, tag, world.Resources, world.Game, TagToIndex, Countries);
        // 3 * 1000 + 2 * (999 + 2000) + 10 * (-500 + 600)
        Assert.Equal(9998, world.Sum(1));
        Assert.Equal(3 * 5000L + 97007535973560L, world.Sum(2));              // the last item's product 2^48 overflows the game's
        Assert.Equal(800, world.Sum(3));
        Assert.Equal(0, world.Sum(0));
        world.Count(0);
        *(nint*)(world.Resources + 8) = 0;                                     // without items the sums are not touched
        ResourceOverride.Calc(world.Self, tag, world.Resources, world.Game, TagToIndex, Countries);
    }

    /// <summary>
    /// The hooks sit where the game asks: the resources call the lookup at +0xD1 for each pair of an active item, ask
    /// whether the item is active at +0x76 (the list's entries at +0x7A0 and their flag at +0x14 of the first one with
    /// the item's id), and take the country's list object at +0x11F8 of the country of the tag.
    /// </summary>
    [Fact]
    public void TheGamesResourcesCallTheLookupAndTheActiveFlagWhereThePartReadsThem()
    {
        var image = Exe.Value;
        var calc = image.FindAll(Performance.Signatures.CountryResourceCalc)[0];
        Assert.Equal(0x120C010, calc - image.Base);
        var code = (byte*)calc;
        nint Call(int at) => (nint)(code + at + 5 + *(int*)(code + at + 1));
        var lookup = image.Function(image.FindAll(Performance.Signatures.ResourceOverrideLookup)[0]).Begin;
        Assert.Equal(0xD152E0, lookup - image.Base);
        Assert.Equal(lookup, Call(0xD1));
        Assert.Equal(0x11F8, *(int*)(code + 0x27));                           // mov r8,[rax+11F8h]: the country's list object
        Assert.Equal((byte)0x44, code[0x32]);                                     // cmp [rsi+44h],edi: the items' count
        var active = (byte*)Call(0x76);
        Assert.Equal(0xD17EE0, (nint)active - image.Base);
        Assert.Equal(0x7AC, *(int*)(active + 0x03));                          // movsxd rax,[rcx+7ACh]
        Assert.Equal(0x7A0, *(int*)(active + 0x14));                          // mov rax,[rcx+7A0h]
        Assert.Equal((byte)0x14, active[0x2D]);                               // cmp dword ptr [rax+14h],0: the entry's pairs are its flag
    }
}
