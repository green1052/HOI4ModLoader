using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The state's resource amount and export on paper: the shares of the base, the modifier and the entry, and where in the game the part reads them.</summary>
public unsafe class StateResourceAmountTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private const int TagToIndex = 0x340, Table = 0x348, Countries = 0x310, Array = 0x368;
    private const uint Add = 0x301, First = 0x302, Extra = 0x303, Last = 0x304, Local = 0x223;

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
    /// A holder (its own tag 3) whose state at +0x80 owns a modifier with the four ids and the local one, keeps the
    /// resource's entry and base, and whose small slot and bases are set for two resources; the resource's id is 1 and
    /// the game static's fuel none. The raw tag 5 is of another country than the tag 3.
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x2000);
        internal readonly nint Holder, State, Resource, Game;
        internal readonly StateResourceOutput.World Layout;

        internal World()
        {
            var m = _memory;
            Holder = m; State = m + 0x400; Resource = m + 0xE00; Game = m + 0x1800;
            var holder = (byte*)Holder; var state = (byte*)State; var resource = (byte*)Resource;
            *(int*)(holder + 0x18) = 3;
            *(nint*)(holder + 0x80) = State;
            *(nint*)(holder + 0x90) = m + 0x1000; *(int*)(holder + 0x9C) = 2;
            *(nint*)(holder + 0x140) = m + 0x1100; *(int*)(holder + 0x14C) = 2;
            *(nint*)(holder + 0x2A0) = m + 0x1200; *(int*)(holder + 0x2AC) = 2;
            *(long*)(m + 0x1000) = 10000; *(long*)(m + 0x1010) = 50000;     // the small slot's factors (the longs between are not read)
            *(long*)(m + 0x1200) = 1000; *(long*)(m + 0x1210) = 2000;       // the bases
            *(long*)(holder + 0x348) = 60000; *(long*)(holder + 0x3D8) = 50000;
            *(nint*)(holder + 0x3E0) = m + 0x1300;                          // the controller pairs: none
            *(nint*)(state + 0x30) = m + 0xD00;                              // the definition: its (amount, key) pairs
            *(nint*)(m + 0xD00 + 0xF8) = m + 0x1400; *(int*)(m + 0xD00 + 0x104) = 1;
            *(long*)(m + 0x1400) = 1000; *(int*)(m + 0x1408) = 7;
            *(nint*)(state + 0x1C0) = m + 0x1500;                            // the resource entries, 16 bytes each
            *(long*)(m + 0x1500 + 16) = 5000;
            *(nint*)(state + 0x558) = m + 0x1600; *(int*)(state + 0x558 + 0x0C) = 5;
            (uint, long)[] entries = [(Add, 30000), (First, 20000), (Extra, 40000), (Last, 700), (Local, 50000)];
            for (var i = 0; i < entries.Length; i++)
            {
                *(uint*)(m + 0x1600 + 16 * i) = entries[i].Item1;
                *(long*)(m + 0x1600 + 16 * i + 8) = entries[i].Item2;
            }
            *(int*)(resource + 8) = 7; *(int*)(resource + 0xD8) = 1;
            *(uint*)(resource + 0xF0) = Add; *(uint*)(resource + 0xF4) = First; *(uint*)(resource + 0xF8) = Extra; *(uint*)(resource + 0xFC) = Last;
            *(nint*)(Game + TagToIndex) = m + 0x1900;                        // the game state's tag table and country array
            *(nint*)(Game + Countries) = m + 0x1950;
            *(int*)(m + 0x1900 + 4 * 5) = 1;
            *(nint*)(m + 0x1A00) = Game;                                     // the game state's slot
            *(nint*)(m + 0x1A10) = m + 0x1B00;                               // the game static's slot: its object at +0x1B00
            *(nint*)(m + 0x1B00 + 0x60) = m + 0x1C00;
            *(int*)(m + 0x1C00 + 0xD8) = -1;                                 // no fuel resource
            Layout = new StateResourceOutput.World(m + 0x1A00, TagToIndex, Countries, (byte*)(m + 0x1A10), 0x5B8, (delegate* unmanaged<nint, nint, uint, nint>)&Value);
        }

        /// <summary>Gives one of the modifier's ids its value.</summary>
        internal void Modifier(uint id, long value)
        {
            for (var i = 0; i < 5; i++)
                if (*(uint*)(_memory + 0x1600 + 16 * i) == id) *(long*)(_memory + 0x1600 + 16 * i + 8) = value;
        }
        internal void Flag(byte on) => *(byte*)(State + 0x1B4) = on;
        internal void ExtraFlag(byte on) => *(byte*)(State + 0x1B5) = on;
        internal void ExtraInt(int on) => *(int*)(State + 0x8BC) = on;
        internal void Id(int id) => *(int*)(Resource + 0xD8) = id;
        /// <summary>One controller pair, for the resource's key, naming the tag 5.</summary>
        internal void Pair(int key, int tag) { *(int*)(_memory + 0x1300) = key; *(int*)(_memory + 0x1304) = tag; *(int*)(Holder + 0x3EC) = 1; }
        internal void NoPairs() => *(int*)(Holder + 0x3EC) = 0;
        internal void NoState() => *(nint*)(Holder + 0x80) = 0;
        internal void NoArray() => *(nint*)(Holder + 0x90) = 0;
        public void Dispose() => NativeMemory.Free((void*)_memory);
    }

    [Fact]
    public void TheAmountIsTheBaseTheAdditionAndTheEntryTimesTheTwoFactors()
    {
        using var world = new World();
        var layout = world.Layout;
        // (1000 + 30000 + 5000) * 120000 / 100000 * 150000 / 100000
        world.Flag(1);
        Assert.Equal(64800, StateResourceAmount.Amount(world.State, world.Resource, Local, layout));
        world.Id(0);                                                        // the first resource's entry is nothing
        Assert.Equal(55800, StateResourceAmount.Amount(world.State, world.Resource, Local, layout));
        world.Id(1);
        world.Flag(0);                                                       // no addition without the flag
        Assert.Equal(10800, StateResourceAmount.Amount(world.State, world.Resource, Local, layout));
        world.Flag(1);
        world.Modifier(First, -100000);                                     // a factor of 1 or less counts for nothing
        Assert.Equal(0, StateResourceAmount.Amount(world.State, world.Resource, Local, layout));
        world.Modifier(First, -99999);                                      // 36000 * 1 / 100000 is nothing as well
        Assert.Equal(0, StateResourceAmount.Amount(world.State, world.Resource, Local, layout));
        world.Modifier(First, 20000);
        world.Modifier(Local, -100000);
        Assert.Equal(0, StateResourceAmount.Amount(world.State, world.Resource, Local, layout));
        world.Modifier(Local, -99999);                                      // 43200 * 1 / 100000
        Assert.Equal(0, StateResourceAmount.Amount(world.State, world.Resource, Local, layout));
    }

    [Fact]
    public void TheExportIsTheOutputLessTheTakenSharePlusTheExtraScaledLessTheLastValue()
    {
        using var world = new World();
        var layout = world.Layout;
        long Export(long ratio, long factor, long scale) => StateResourceAmount.Export(world.Holder, world.Resource, ratio, factor, scale, world.Game, TagToIndex, layout);
        // The output 1350 ((2000 + 10000 * 50000 / 100000 * 50000 / 100000) * 30000 / 100000) less the taken 3000
        // (50000 * 20000 / 100000 * 30000 / 100000) is nothing to scale, and the last value 700 comes off.
        Assert.Equal(-700, Export(30000, 20000, 10000));
        world.ExtraFlag(1);                                                 // the state's extra resource is added
        Assert.Equal(22310, Export(30000, 20000, 10000));                    // (1350 - 3000 + 40000) * 60000 / 100000 - 700
        world.ExtraFlag(0);
        world.ExtraInt(1);
        Assert.Equal(22310, Export(30000, 20000, 10000));
        world.ExtraInt(0);
        Assert.Equal(1910, Export(30000, -20000, 10000));                    // a negative factor gives back: (1350 + 3000) * 60000 / 100000 - 700
        Assert.Equal(-700, Export(30000, 20000, 0));                         // the factor's share of the output is gone: 600 - 3000
        Assert.Equal(500, Export(100000, 0, 0));                             // nothing taken: 2000 * 60000 / 100000, and the last value off
        world.Pair(1, 5);                                                   // the pair with the resource's key names the tag 5, of another country
        Assert.Equal(0, Export(30000, 20000, 10000));
        world.NoPairs();
        world.Id(2);                                                        // past the array's count
        Assert.Equal(0, Export(30000, 20000, 10000));
        world.Id(-1);
        Assert.Equal(0, Export(30000, 20000, 10000));
        world.Id(1);
        world.NoState();
        Assert.Equal(0, Export(30000, 20000, 10000));
        world.NoArray();
        Assert.Equal(0, Export(30000, 20000, 10000));
        Assert.Equal(0, StateResourceAmount.Export(0, world.Resource, 30000, 20000, 10000, world.Game, TagToIndex, layout));
        Assert.Equal(0, StateResourceAmount.Export(world.Holder, 0, 30000, 20000, 10000, world.Game, TagToIndex, layout));
    }

    /// <summary>
    /// The part reads what the game reads: the amount asks CModifier::GetValue for the local factor's id right after
    /// the mov r8d that names it, and the export asks the controller match, the state's extra resource and the output
    /// calc in that order, taking the last value off through a function that asks the modifier for the id at +0xFC.
    /// </summary>
    [Fact]
    public void TheGameNamesTheLocalFactorAndTheExportAsksTheMatchTheExtraAndTheOutputWhereThePartReadsThem()
    {
        var image = Exe.Value;
        var value = image.FindAll(Performance.Signatures.ModifierGetValue)[0];
        var at = image.FindAll(Performance.Signatures.StateResourceAmount)[0];
        Assert.Equal(0xA204D0, at - image.Base);
        var code = (byte*)at;
        var getValue = (delegate* unmanaged<nint, nint, uint, nint>)value;
        Assert.Equal(0x223u, StateResourceAmount.LocalFactor(code, (int)(image.Function(at).End - at), getValue));
        Assert.Equal((byte)0x41, code[0x409]);                              // mov r8d,223h, then the call to CModifier::GetValue
        Assert.Equal((byte)0xB8, code[0x40A]);
        Assert.Equal(value, (nint)(code + 0x417 + 5 + *(int*)(code + 0x418)));
        Assert.Throws<InvalidOperationException>(() => StateResourceAmount.LocalFactor(code, 0x410, getValue)); // the call is not in sight yet
        Assert.Throws<InvalidOperationException>(() => StateResourceAmount.LocalFactor(code, 0x200, getValue)); // nothing before +0x200

        var export = image.FindAll(Performance.Signatures.StateResourceExport)[0];
        Assert.Equal(0xD0FB40, export - image.Base);
        var e = (byte*)export;
        nint Call(byte* function, int at) => (nint)(function + at + 5 + *(int*)(function + at + 1));
        Assert.Equal(image.FindAll(Performance.Signatures.StateControllerMatch)[0], Call(e, 0x1B));
        var extra = (byte*)Call(e, 0x72);
        Assert.Equal(Call(e, 0xAF), image.FindAll(Performance.Signatures.StateResourceOutput)[0]);
        Assert.Equal(0x8BC, *(int*)(extra + 0x1F));                          // the extra is 0 unless the state's int at +0x8BC or byte at +0x1B5 is set
        Assert.Equal(0x1B5, *(int*)(extra + 0x28));
        Assert.Equal(0xF8, *(int*)(extra + 0x43));                           // else the state's modifier is asked for the definition's id at +0xF8
        Assert.Equal(value, Call(extra, 0x52));
        var last = (byte*)Call(e, 0x111);
        Assert.Equal(0xFC, *(int*)(last + 0x33));                            // ... and at +0xFC for the last value
        Assert.Equal(value, Call(last, 0x3A));
    }
}
