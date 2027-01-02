using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The air wings' flag sum on paper: the groups whose definition has the flag, over the bases with the country's slot; the game's flag test and air data call.</summary>
public unsafe class AirWingFlagSumTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private const int TagToIndex = 0x340;

    /// <summary>The air data getter on paper: the pointer at +0x100 of the country.</summary>
    [UnmanagedCallersOnly] private static nint AirData(nint country) => *(nint*)(country + 0x100);

    /// <summary>
    /// A country (its raw tag 1, the index 0) whose air data lists three bases: the first has the country's slot with
    /// three groups (definitions with the flags 1, 4 and 0; planes 5, 7 and 9), the second none for the country, the
    /// third one group (flags 5, planes 2).
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x5000);
        internal readonly nint Country, Game;

        internal World()
        {
            var m = _memory;
            Country = m; Game = m + 0x340;
            *(nint*)(Game + TagToIndex) = m + 0x380; *(uint*)(m + 0x380 + 4) = 0;
            *(int*)(Country + 8) = 1;
            var air = m + 0x1000;
            *(nint*)(Country + 0x100) = air;
            *(nint*)(air + 0x10) = m + 0x1100; *(int*)(air + 0x1C) = 3;
            ((nint*)(m + 0x1100))[0] = m + 0x1200; ((nint*)(m + 0x1100))[1] = m + 0x1400; ((nint*)(m + 0x1100))[2] = m + 0x1600;
            Base(m + 0x1200, m + 0x1300, m + 0x2000, [(1UL, 5), (4UL, 7), (0UL, 9)]);
            Base(m + 0x1400, m + 0x1500, 0, []);                                        // no slot for the country
            Base(m + 0x1600, m + 0x1700, m + 0x3B00, [(5UL, 2)]);
        }

        /// <summary>A base with three places for slots, the first being <paramref name="slot"/>, and its groups.</summary>
        private void Base(nint airBase, nint slots, nint slot, (ulong, int)[] groups)
        {
            var m = _memory;
            *(int*)(airBase + 0x3C) = 3; *(nint*)(airBase + 0x30) = slots; ((nint*)slots)[0] = slot;
            if (slot == 0) return;
            *(nint*)(slot + 0xB8) = slot + 0x100; *(int*)(slot + 0xB8 + 0xC) = groups.Length;
            for (var g = 0; g < groups.Length; g++)
            {
                var group = slot + 0x200 + 0x800 * g;
                ((nint*)(slot + 0x100))[g] = group;
                *(nint*)(group + 0x20) = group + 0x80; *(ulong*)(group + 0x80 + 0x5B0) = groups[g].Item1;
                *(nint*)(group + 0x28) = group + 0x40; *(int*)(group + 0x34) = 1; ((nint*)(group + 0x40))[0] = group + 0x60;
                *(int*)(group + 0x60 + 0x7C) = groups[g].Item2;
            }
        }
        internal void NoAirBases() => *(int*)(_memory + 0x1000 + 0x1C) = 0;
        public void Dispose() => NativeMemory.Free((void*)_memory);
    }

    [Fact]
    public void TheSumIsThePlanesOfTheGroupsWhoseDefinitionMeetsTheMaskOverTheBasesWithTheCountrysSlot()
    {
        using var world = new World();
        int Sum(ulong mask) => AirWingFlagSum.Sum(world.Country, mask, world.Game, TagToIndex, &AirData, 0x5B0);
        Assert.Equal(5 + 7 + 2, Sum(5));                  // every flag of the mask: the definitions 1, 4 and 5
        Assert.Equal(7 + 2, Sum(4));                      // the definitions 4 and 5
        Assert.Equal(0, Sum(8));
        Assert.Equal(0, Sum(0));
        Assert.Equal(5 + 7 + 2, Sum(~0UL));            // a full mask is met by every definition with a flag; the one without never
        world.NoAirBases();
        Assert.Equal(0, Sum(5));
    }

    /// <summary>
    /// The game asks the air data at +0x14 (0x7429B0), tests the definition's flags at +0xD7 (the field +0x5B0 of the
    /// definition at +0x20 of the group) and asks each group for its planes at +0xE0 (0xFE64B0, which sums its wings'
    /// counts at +0x7C).
    /// </summary>
    [Fact]
    public void TheGameTestsTheDefinitionsFlagsAndAsksTheGroupsPlanesWhereThePartReadsThem()
    {
        var image = Exe.Value;
        var at = image.Function(image.FindAll(Performance.Signatures.AirWingFlagSum)[0]).Begin;   // the root of the split function
        Assert.Equal(0x73C5C0, at - image.Base);
        var code = (byte*)at;
        nint Call(int offset) => (nint)(code + offset + 5 + *(int*)(code + offset + 1));
        Assert.Equal(0x7429B0, Call(0x14) - image.Base);
        Assert.Equal(0x5B0, AirWingFlagSum.Flags(code));
        Assert.Equal((byte)0x48, code[0xD7]);                                           // test [rax+5B0h],rbp
        Assert.Equal((byte)0x85, code[0xD8]);
        Assert.Equal(0xFE64B0, Call(0xE0) - image.Base);
        var planes = (byte*)Call(0xE0);
        Assert.Equal((byte)0x28, planes[3]);                                           // mov rdx,[rcx+28h]
        Assert.Equal((byte)0x34, planes[9]);                                           // movsxd rcx,[rcx+34h]
        Assert.Equal((byte)0x7C, planes[0x29]);                                        // add eax,[rcx+7Ch]
        var none = (byte*)NativeMemory.AllocZeroed(0x120);
        try { Assert.Throws<InvalidOperationException>(() => AirWingFlagSum.Flags(none)); } // no test: the part stays off
        finally { NativeMemory.Free(none); }
    }
}
