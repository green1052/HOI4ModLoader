using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>A state's resource output on paper: the two arrays' shares, the fuel's modifier, and where in the game the part reads them.</summary>
public unsafe class StateResourceOutputTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private const int TagToIndex = 0x340, Table = 0x348, Countries = 0x310, Array = 0x368;

    /// <summary>CModifier::GetValue on paper: the value of the id's entry in the modifier's (id, value) pairs, else 0.</summary>
    [UnmanagedCallersOnly] private static nint Value(nint modifier, nint result, uint id)
    {
        var entries = (byte*)*(nint*)modifier;
        for (var i = 0; i < *(int*)(modifier + 0x0C); i++)
            if (*(uint*)(entries + 16L * i) == id)
            {
                *(long*)result = *(long*)(entries + 16L * i + 8);
                return result;
            }
        *(long*)result = 0;
        return result;
    }

    /// <summary>
    /// A state whose bases at +0x2A0 hold three resources (1000, 2000 and 3000), its small slot at +0x90 two
    /// (factors 50000 and 100000) and its other at +0x140 three (10000, 20000 and 30000); the game static's fuel is
    /// none at first; the owner is the tag 1, whose country's modifier holds 0xDD (25000).
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x1000);
        private readonly nint _tag = (nint)NativeMemory.AllocZeroed(0x100);
        private readonly nint _country = (nint)NativeMemory.AllocZeroed(0x600);
        private readonly nint _game = (nint)NativeMemory.AllocZeroed(0x400);
        internal readonly byte* State;
        internal readonly StateResourceOutput.World Layout;

        internal World()
        {
            var state = _memory;
            State = (byte*)state;
            var bases = _memory + 0xA00; var small = _memory + 0x600; var big = _memory + 0x700;
            *(nint*)(state + 0x2A0) = bases; *(int*)(state + 0x2AC) = 3;
            *(nint*)(state + 0x90) = small; *(int*)(state + 0x9C) = 2;
            *(nint*)(state + 0x140) = big; *(int*)(state + 0x14C) = 3;
            *(long*)(bases + 0) = 1000; *(long*)(bases + 8) = 999;             // two longs per resource; the second is not read
            *(long*)(bases + 16) = 2000; *(long*)(bases + 24) = 999;
            *(long*)(bases + 32) = 3000; *(long*)(bases + 40) = 999;
            *(long*)(small + 0) = 50000; *(long*)(small + 16) = 100000;
            *(long*)(big + 0) = 10000; *(long*)(big + 16) = 20000; *(long*)(big + 32) = 30000;
            *(long*)(state + 0x3D8) = 50000;
            *(nint*)(state + 0x80) = _tag;
            *(int*)(_tag + 0xCC) = 1;                                           // the owner's raw tag, where the game reads it
            *(nint*)(_game + TagToIndex) = _game + Table;                       // the tag 1 is the country 0
            *(nint*)(_game + Countries) = _game + Array;
            *(nint*)(_game + Array) = _country;
            *(nint*)(_country + 0x5B8) = _memory + 0x820;                       // the country's modifier, inline at +0x5B8: (0xDD, 25000)
            *(int*)(_country + 0x5B8 + 0x0C) = 1;
            *(uint*)(_memory + 0x820) = 0xDD; *(long*)(_memory + 0x828) = 25000;
            *(nint*)(_memory + 0x900) = _memory + 0x940;                        // the game static's slot: its object at +0x940
            *(nint*)(_memory + 0x940 + 0x60) = _memory + 0xB00;                  // whose +0x60 is the holder of the fuel's id
            *(int*)(_memory + 0xB00 + 0xD8) = -1;                                // no fuel resource
            *(nint*)(_memory + 0x980) = _game;                                  // the game state's slot
            Layout = new StateResourceOutput.World(_memory + 0x980, TagToIndex, Countries, (byte*)(_memory + 0x900), 0x5B8, (delegate* unmanaged<nint, nint, uint, nint>)&Value);
        }

        /// <summary>Makes the game static's fuel the resource.</summary>
        internal void Fuel(int resource) => *(int*)(_memory + 0xB00 + 0xD8) = resource;
        /// <summary>Gives the owner's modifier's entry its value.</summary>
        internal void Modifier(long value) => *(long*)(_memory + 0x828) = value;
        internal void NoOwner() => *(nint*)(_memory + 0x80) = 0;
        internal void NoCountry() => *(nint*)(_game + Array) = 0;
        internal void NoBaseArray() => *(nint*)(_memory + 0x2A0) = 0;
        internal void SmallCount(int count) => *(int*)(_memory + 0x9C) = count;
        public void Dispose()
        {
            NativeMemory.Free((void*)_memory);
            NativeMemory.Free((void*)_tag);
            NativeMemory.Free((void*)_country);
            NativeMemory.Free((void*)_game);
        }
    }

    [Fact]
    public void TheOutputIsTheBaseWithItsScaledFactorAndTheFuelsBaseIsScaledByTheOwnersModifier()
    {
        using var world = new World();
        var state = (nint)world.State;
        var layout = world.Layout;
        // (1000 + 20000 * 10000 / 100000 * 50000 / 100000) * 30000 / 100000
        Assert.Equal(600, StateResourceOutput.Calc(state, 0, 30000, 20000, 0, layout));
        Assert.Equal(1800, StateResourceOutput.Calc(state, 0, 30000, 20000, 1, layout));  // the small slot's factor
        Assert.Equal(1800, StateResourceOutput.Calc(state, 2, 30000, 20000, 0, layout));
        Assert.Equal(0, StateResourceOutput.Calc(state, 2, 30000, 20000, 1, layout));     // past the small slot's count
        Assert.Equal(0, StateResourceOutput.Calc(state, 3, 30000, 20000, 0, layout));     // past the bases' count
        Assert.Equal(0, StateResourceOutput.Calc(state, -1, 30000, 20000, 0, layout));
        Assert.Equal(0, StateResourceOutput.Calc(0, 0, 30000, 20000, 0, layout));
        Assert.Equal(0, StateResourceOutput.Calc(state, 0, 30000, -20000, 0, layout));    // the scaled factor takes the base to nothing

        // The fuel: (25000 + 100000) / 100000 of the base, then as the others: (2000 * 1.25 + 2000) * 30000 / 100000.
        world.Fuel(1);
        Assert.Equal(1350, StateResourceOutput.Calc(state, 1, 30000, 20000, 0, layout));
        Assert.Equal(600, StateResourceOutput.Calc(state, 0, 30000, 20000, 0, layout));   // the others are as before
        world.SmallCount(1);
        Assert.Equal(0, StateResourceOutput.Calc(state, 1, 30000, 20000, 1, layout));
        Assert.Equal(1350, StateResourceOutput.Calc(state, 1, 30000, 20000, 0, layout));  // the other slot is not affected
        world.Modifier(-100000);
        Assert.Equal(600, StateResourceOutput.Calc(state, 1, 30000, 20000, 0, layout));   // the base counts for nothing
        world.Modifier(-50000);
        Assert.Equal(900, StateResourceOutput.Calc(state, 1, 30000, 20000, 0, layout));   // half of it
        world.NoOwner();
        Assert.Equal(0, StateResourceOutput.Calc(state, 1, 30000, 20000, 0, layout));
    }

    [Fact]
    public void WithoutACountryOrAnArrayTheOutputIsZero()
    {
        using var world = new World();
        var state = (nint)world.State;
        var layout = world.Layout;
        world.Fuel(1);
        world.NoCountry();
        Assert.Equal(0, StateResourceOutput.Calc(state, 1, 30000, 20000, 0, layout));
        world.NoBaseArray();
        Assert.Equal(0, StateResourceOutput.Calc(state, 0, 30000, 20000, 0, layout));
    }

    /// <summary>
    /// The part reads what the game reads: the call to CModifier::GetValue at +0xCE is preceded by the lea of the
    /// owner's modifier (the country's +0x5B8, the shadow's offset), and the game static is asked at +0x98 through a
    /// getter whose slot is the one the part reads.
    /// </summary>
    [Fact]
    public void TheGameAsksTheFuelIdOfTheGameStaticAndTheOwnersModifierWhereThePartReadsThem()
    {
        var image = Exe.Value;
        var at = image.FindAll(Performance.Signatures.StateResourceOutput)[0];
        Assert.Equal(0xD17C40, at - image.Base);
        var code = (byte*)at;
        var whole = (int)(image.Function(at).End - at);
        var value = image.FindAll(Performance.Signatures.ModifierGetValue)[0];
        var call = StateValues.Called(code, whole, value);
        Assert.Equal(0xCE, call - code);
        Assert.Equal(value, (nint)call + 5 + *(int*)(call + 1));
        Assert.Equal((byte)0x88, call[-5]);
        var calculate = image.FindAll(Performance.Signatures.CountryCalcModifier)[0];
        Assert.Equal(ModifierShadow.ModifierAt(calculate, value, image.FindAll(Performance.Signatures.ModifierClear)[0]), *(int*)(call - 4));

        var slot = StateResourceOutput.StaticSlot(image, code, whole);
        Assert.Equal(0x33EDE50, (nint)slot - image.Base);
        Assert.Equal((byte)0xE8, code[0x98]);                                 // the getter's call, then mov rcx,[rax+60h]; cmp ebp,[rcx+0D8h]
        var getter = code + 0x98 + 5 + *(int*)(code + 0x99);
        Assert.Equal((nint)slot, (nint)(getter + 0x0B + 7 + *(int*)(getter + 0x0B + 3)));   // the getter returns the slot's value
        Assert.Throws<InvalidOperationException>(() => { StateResourceOutput.StaticSlot(image, code, 0x98); }); // the getter is not asked before it is
    }
}
