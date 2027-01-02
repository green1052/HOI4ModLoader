using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>An air base's update on paper: which wings count, the two sums, and the asks of the game's code the part reads.</summary>
public unsafe class AirBaseUpdateTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private const int TagToIndex = 0x340;

    /// <summary>The asks on paper: a byte at the object, a byte at the object, and a byte at +8 of it (the wing's +0x90 has both).</summary>
    [UnmanagedCallersOnly] private static byte Flag(nint at) => *(byte*)at;
    [UnmanagedCallersOnly] private static byte Fuel(nint at) => *(byte*)(at + 8);
    /// <summary>The stat on paper: the long at +0x300 of the wing.</summary>
    [UnmanagedCallersOnly] private static nint Stat(nint wing, nint result, uint zero)
    {
        *(long*)result = *(long*)(wing + 0x300);
        return result;
    }

    /// <summary>
    /// An air base of the raw tag 1 (the index 0) in a manager whose country data (its long at +0xD0 above 0) is the
    /// first of its array, with two wing groups: three wings and one. Every wing without a mission passes its asks;
    /// the mission table's entry of a bit is its index, and the multiplier is 100000.
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x4000);
        internal readonly nint Airbase, Manager, Game;
        internal readonly AirBaseUpdate.Asks Asks;

        internal World()
        {
            var m = _memory;
            Airbase = m; Manager = m + 0x100; Game = m + 0x340;
            *(nint*)(Game + TagToIndex) = m + 0x380; *(uint*)(m + 0x380 + 4) = 0;      // the raw tag 1 is the index 0
            *(nint*)(Manager + 0x30) = m + 0x400; *(nint*)(m + 0x400) = m + 0x500;   // the country data
            *(long*)(m + 0x500 + 0xD0) = 5;
            *(int*)(Airbase + 0xB0) = 1;
            *(nint*)(Airbase + 0xB8) = m + 0x600; *(int*)(Airbase + 0xC4) = 2;      // the groups
            ((nint*)(m + 0x600))[0] = m + 0x700; ((nint*)(m + 0x600))[1] = m + 0x780;
            *(nint*)(m + 0x700 + 0x28) = m + 0x800; *(int*)(m + 0x700 + 0x34) = 3;  // the first group's three wings
            *(nint*)(m + 0x780 + 0x28) = m + 0x830; *(int*)(m + 0x780 + 0x34) = 1;  // the second's one
            for (var w = 0; w < 4; w++)
            {
                var wing = m + 0x1000 + 0x400 * w;
                ((nint*)(w < 3 ? m + 0x800 : m + 0x830))[w < 3 ? w : 0] = wing;
                *(uint*)(wing + 0xA0) = 1u << 11;                                     // the flag a wing without a mission needs
                *(byte*)(wing + 0x90) = 1;                                            // it may fly
                *(byte*)(wing + 0x98) = 1;                                            // and has fuel
            }
            var table = (long*)(m + 0x3000);
            for (var i = 0; i < 32; i++) table[i] = i;
            *(long*)(m + 0x3100) = 100000;                                            // the multiplier
            Asks = new((delegate* unmanaged<nint, byte>)&Flag, (delegate* unmanaged<nint, byte>)&Flag, (delegate* unmanaged<nint, byte>)&Fuel,
                (delegate* unmanaged<nint, nint, uint, nint>)&Stat, table, (long*)(m + 0x3100), 0x5C0);
        }

        /// <summary>Gives a wing its mission (0: none), its planes, its supply field and its stat.</summary>
        internal void Wing(int w, uint mission, int planes, long supply, long stat)
        {
            var wing = WingAddress(w);
            *(uint*)(wing + 0xA4) = mission; *(int*)(wing + 0x170) = planes; *(int*)(wing + 0x7C) = planes; *(long*)(wing + 0x5C0) = supply; *(long*)(wing + 0x300) = stat;
        }
        internal nint WingAddress(int w) => _memory + 0x1000 + 0x400 * w;
        internal void CountryData(long value) => *(long*)(_memory + 0x500 + 0xD0) = value;
        internal void Other(byte flag) { *(nint*)(Manager + 0x68) = _memory + 0x3200; *(byte*)(_memory + 0x3200 + 0x864) = flag; }
        internal long Planes => *(long*)(Airbase + 0xE0);
        internal long Supply => *(long*)(Airbase + 0xE8);
        internal long Capacity => *(long*)(Airbase + 0xD8);
        public void Dispose() => NativeMemory.Free((void*)_memory);
    }

    [Fact]
    public void BothSumsAreWorkedOutInOnePassOverTheWingsThatCount()
    {
        using var world = new World();
        world.Wing(0, 0x800, 10, 25000, 50000);       // with a mission: 10 * 50000 * 100000 / 100000 * table[11] / 100000
        world.Wing(1, 0, 20, 10000, 25000);           // without one, passing the asks: 20 * 25000 * table[11] / 100000
        world.Wing(2, 0, 99, 10000, 25000);           // without the flag at +0xA0: skipped
        *(uint*)(world.WingAddress(2) + 0xA0) = 0;
        world.Wing(3, 4, 3, 0, 100000);               // the mission 4: 3 * 100000 * table[2] / 100000
        world.Other(0);
        AirBaseUpdate.Update(world.Airbase, world.Manager, 75000, world.Game, TagToIndex, world.Asks);
        Assert.Equal(55 + 55 + 6, world.Planes);
        Assert.Equal(250000 + 200000, world.Supply);  // 10 * 25000 and 20 * 10000, the others nothing
        Assert.Equal(75000, world.Capacity);

        // Each ask of a wing without a mission keeps it from counting.
        *(byte*)(world.WingAddress(1) + 0x48) = 1;    // ordered
        AirBaseUpdate.Update(world.Airbase, world.Manager, 75000, world.Game, TagToIndex, world.Asks);
        Assert.Equal(61, world.Planes);
        *(byte*)(world.WingAddress(1) + 0x48) = 0;
        *(byte*)(world.WingAddress(1) + 0x90) = 0;    // may not fly
        AirBaseUpdate.Update(world.Airbase, world.Manager, 75000, world.Game, TagToIndex, world.Asks);
        Assert.Equal(61, world.Planes);
        *(byte*)(world.WingAddress(1) + 0x90) = 1;
        *(byte*)(world.WingAddress(1) + 0x98) = 0;    // no fuel
        AirBaseUpdate.Update(world.Airbase, world.Manager, 75000, world.Game, TagToIndex, world.Asks);
        Assert.Equal(61, world.Planes);
        *(byte*)(world.WingAddress(1) + 0x98) = 1;
        *(byte*)(world.WingAddress(1) + 0x79) = 1;    // the byte at +0x79
        AirBaseUpdate.Update(world.Airbase, world.Manager, 75000, world.Game, TagToIndex, world.Asks);
        Assert.Equal(61, world.Planes);
        *(byte*)(world.WingAddress(1) + 0x79) = 0;
        *(int*)(world.WingAddress(1) + 0x60) = 5;     // +0x64 below +0x60
        AirBaseUpdate.Update(world.Airbase, world.Manager, 75000, world.Game, TagToIndex, world.Asks);
        Assert.Equal(61, world.Planes);
    }

    [Fact]
    public void WithoutTheCountrysDataOrWhileTheManagerObjectIsSetTheSumsStayNothing()
    {
        using var world = new World();
        world.Wing(0, 0x800, 10, 25000, 50000);
        world.CountryData(0);
        AirBaseUpdate.Update(world.Airbase, world.Manager, 75000, world.Game, TagToIndex, world.Asks);
        Assert.Equal(0, world.Planes);
        Assert.Equal(0, world.Supply);
        Assert.Equal(0, world.Capacity);
        world.CountryData(5);
        world.Other(1);
        AirBaseUpdate.Update(world.Airbase, world.Manager, 75000, world.Game, TagToIndex, world.Asks);
        Assert.Equal(0, world.Planes);
        Assert.Equal(0, world.Capacity);
        world.Other(0);
        AirBaseUpdate.Update(world.Airbase, world.Manager, 75000, world.Game, TagToIndex, world.Asks);
        Assert.Equal(55, world.Planes);
        Assert.Equal(250000, world.Supply);
    }

    /// <summary>
    /// The part reads what the game reads: the update's two calls before its sums name the planes' function (0xFE5500)
    /// and the supply's one (0xFE5220); the planes' asks the wing at +0x48 (0xB660A0) and twice at +0x90 (0x100AB10,
    /// 0x100AA00), reads the mission table's slot and the multiplier, and asks the stat (0xFE9960); the supply's
    /// multiplies by the wing's +0x5C0. The manager object's byte at +0x864 is what the update's call at +0x134 reads.
    /// </summary>
    [Fact]
    public void TheGameNamesTheWingsAsksTheTableTheMultiplierAndTheSupplyFieldWhereThePartReadsThem()
    {
        var image = Exe.Value;
        var at = image.FindAll(Performance.Signatures.AirBaseUpdate)[0];
        Assert.Equal(0xCB8B50, at - image.Base);
        var asks = AirBaseUpdate.Resolve(image, (byte*)at, (int)(image.Function(at).End - at));
        Assert.Equal(0xB660A0, (nint)asks.Order - image.Base);
        Assert.Equal(0x100AB10, (nint)asks.MayFly - image.Base);
        Assert.Equal(0x100AA00, (nint)asks.HasFuel - image.Base);
        Assert.Equal(0xFE9960, (nint)asks.Stat - image.Base);
        Assert.Equal(0x33F7AE0, (nint)asks.Table - image.Base);
        Assert.Equal(0x33F5EB8, (nint)asks.Multiplier - image.Base);
        Assert.Equal(0x5C0, asks.Supply);
        var code = (byte*)at;
        var flag = (byte*)(code + 0x134 + 5 + *(int*)(code + 0x135));                                 // the call that reads the manager object
        Assert.Equal(0x864, *(int*)(flag + 3));                                                       // movzx eax,byte ptr [rcx+864h]
        Assert.Equal((nint)0xFE5500 + image.Base, (nint)(code + 0x16B + 5 + *(int*)(code + 0x16C)));   // the planes' call
        Assert.Equal((nint)0xFE5220 + image.Base, (nint)(code + 0x182 + 5 + *(int*)(code + 0x183)));   // the supply's
        Assert.Throws<InvalidOperationException>(() => AirBaseUpdate.Resolve(image, code, 0x170));        // before the calls: the part stays off
    }
}
