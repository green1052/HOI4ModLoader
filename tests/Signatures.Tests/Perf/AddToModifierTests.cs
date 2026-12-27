using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A dynamic modifier's entries on made-up data: what a scope is bound to for a container and for an entry, and the
/// game's own function against the helpers it is given.
/// </summary>
public unsafe class AddToModifierTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [Fact]
    public void TheContainerBindsTheScopeToItsCountryThenItsObjectThenItsIntThenItsPair()
    {
        var memory = (nint)NativeMemory.AllocZeroed(0x40);
        try
        {
            Assert.Equal(4, AddToModifier.ContainerTarget(memory));
            *(int*)(memory + 0x20) = 5;
            Assert.Equal(3, AddToModifier.ContainerTarget(memory));
            *(int*)(memory + 0x20) = 0;
            *(int*)(memory + 0x1C) = 1;
            Assert.Equal(3, AddToModifier.ContainerTarget(memory));
            *(int*)(memory + 0x1C) = 0;
            *(int*)(memory + 0x18) = -1;
            Assert.Equal(4, AddToModifier.ContainerTarget(memory));
            *(int*)(memory + 0x18) = 7;
            Assert.Equal(2, AddToModifier.ContainerTarget(memory));
            *(nint*)(memory + 0x10) = (nint)0x11000;
            Assert.Equal(1, AddToModifier.ContainerTarget(memory));
            *(nint*)(memory + 0x08) = (nint)0x12000;
            Assert.Equal(0, AddToModifier.ContainerTarget(memory));
        }
        finally { NativeMemory.Free((void*)memory); }
    }

    [Fact]
    public void AnEntryBindsTheScopeToItsCountryElseItsStateElseTheContainersTarget()
    {
        var memory = (nint)NativeMemory.AllocZeroed(0x40);
        try
        {
            Assert.Equal(2, AddToModifier.EntryTarget(memory));
            *(int*)(memory + AddToModifier.EntryState) = 3;
            Assert.Equal(1, AddToModifier.EntryTarget(memory));
            *(int*)(memory + AddToModifier.EntryTag) = -1;
            Assert.Equal(1, AddToModifier.EntryTarget(memory));
            *(int*)(memory + AddToModifier.EntryTag) = 1;
            Assert.Equal(0, AddToModifier.EntryTarget(memory));
            *(int*)(memory + AddToModifier.EntryState) = 0;
            Assert.Equal(0, AddToModifier.EntryTarget(memory));
        }
        finally { NativeMemory.Free((void*)memory); }
    }

    [Fact]
    public void TheGamesFunctionCallsEachHelperWhereExpectedAndReadsTheDefinitionsDatabase()
    {
        var image = Game.Value;
        nint Find(string pattern) => image.FindAll(pattern)[0];
        var add = Find(Performance.Signatures.AddToModifier);
        AddToModifier.Check(add, Find(Performance.Signatures.ScopeConstructor), Find(Performance.Signatures.ScopeSetCountry), Find(Performance.Signatures.ScopeSetObject), Find(Performance.Signatures.ScopeSetInt),
            Find(Performance.Signatures.ScopeSetPair), Find(Performance.Signatures.ModifierIsEmpty), Find(Performance.Signatures.ModifierAddModifier), Find(Performance.Signatures.ScriptedValue),
            Find(Performance.Signatures.ModifierAddSingle), Find(Performance.Signatures.ScopeDestructor));
        Assert.True(image.InData(AddToModifier.Definitions(add), 8), "the modifier definitions' database slot is not in the game's data");
    }
}
