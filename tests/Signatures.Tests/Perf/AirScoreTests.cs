using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>A country's air score on paper: the wings' terms, the slots that count, and where in the game the part reads the stat and the multiplier.</summary>
public unsafe class AirScoreTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private const int TagToIndex = 0x340;

    /// <summary>The air data getter on paper: the pointer at +0x100 of the country.</summary>
    [UnmanagedCallersOnly] private static nint AirData(nint country) => *(nint*)(country + 0x100);

    /// <summary>
    /// A country (its raw tag 1, the index 0) whose air data lists two bases: the first has the country's slot with
    /// two groups, the second none for the country. A wing with a mission byte of -1 takes its own row's stat, one
    /// with a mission the mission table's row. The multiplier is 100000.
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x8000);
        internal readonly nint Country, Game;
        internal readonly long* Multiplier;

        internal World()
        {
            var m = _memory;
            Country = m; Game = m + 0x340;
            *(nint*)(Game + TagToIndex) = m + 0x380; *(uint*)(m + 0x380 + 4) = 0;        // the raw tag 1 is the index 0
            *(int*)(Country + 8) = 1;
            var air = m + 0x1000;
            *(nint*)(Country + 0x100) = air;
            *(nint*)(air + 0x10) = m + 0x1100; *(int*)(air + 0x1C) = 2;                   // the bases
            var first = m + 0x1200; var second = m + 0x1400;
            ((nint*)(m + 0x1100))[0] = first; ((nint*)(m + 0x1100))[1] = second;
            *(int*)(first + 0x3C) = 3; *(nint*)(first + 0x30) = m + 0x1300; ((nint*)(m + 0x1300))[0] = m + 0x2000;
            *(int*)(second + 0x3C) = 3; *(nint*)(second + 0x30) = m + 0x1500;              // the country's slot there is nothing
            *(nint*)(m + 0x2000 + 0xB8) = m + 0x2100; *(int*)(m + 0x2000 + 0xB8 + 0xC) = 2; // the slot's groups
            ((nint*)(m + 0x2100))[0] = m + 0x2200; ((nint*)(m + 0x2100))[1] = m + 0x2300;
            *(nint*)(m + 0x2200 + 0x28) = m + 0x2400; *(int*)(m + 0x2200 + 0x34) = 2;      // two wings, then one
            *(nint*)(m + 0x2300 + 0x28) = m + 0x2480; *(int*)(m + 0x2300 + 0x34) = 1;
            ((nint*)(m + 0x2400))[0] = m + 0x3000; ((nint*)(m + 0x2400))[1] = m + 0x4000; ((nint*)(m + 0x2480))[0] = m + 0x5000;
            Wing(m + 0x3000, -1, 10, 50000);                                            // its own row
            Wing(m + 0x4000, 2, 20, 25000);                                             // the mission table's row 2
            Wing(m + 0x5000, 0, 3, -1000);                                              // the mission table's row 0
            *(long*)(m + 0x6000) = 100000;
            Multiplier = (long*)(m + 0x6000);
        }

        /// <summary>A wing of 0x1000 bytes: its mission byte (its table at +0x970 with rows of 0x278 bytes, each with the stat 0x33), its planes and its stat.</summary>
        private static void Wing(nint wing, int mission, int planes, long stat)
        {
            *(sbyte*)(wing + 0x970 + 0x18) = (sbyte)mission;
            *(nint*)(wing + 0x970) = wing + 0x100;
            *(int*)(wing + 0x7C) = planes;
            if (mission < 0) *(long*)(wing + 0x390 + 0x33 * 8) = stat;
            else *(long*)(wing + 0x100 + mission * 0x278L + 0x33 * 8) = stat;
        }
        internal void SecondBaseSlotForTheCountry()
        {
            *(nint*)(_memory + 0x1500) = _memory + 0x6100;
            *(nint*)(_memory + 0x6100 + 0xB8) = _memory + 0x6200; *(int*)(_memory + 0x6100 + 0xB8 + 0xC) = 1;
            ((nint*)(_memory + 0x6200))[0] = _memory + 0x6300;
            *(nint*)(_memory + 0x6300 + 0x28) = _memory + 0x6400; *(int*)(_memory + 0x6300 + 0x34) = 1;
            ((nint*)(_memory + 0x6400))[0] = _memory + 0x7000;
            Wing(_memory + 0x7000, 1, 7, 30000);
        }
        internal void NoAirData() => *(nint*)(Country + 0x100) = 0;
        public void Dispose() => NativeMemory.Free((void*)_memory);
    }

    [Fact]
    public void TheScoreIsTheSumOfTheWingsTermsOverTheBasesWithTheCountrysSlotTimesTheMultiplier()
    {
        using var world = new World();
        long Score() => AirScore.Score(world.Country, world.Game, TagToIndex, &AirData, world.Multiplier);
        // 10 * 50000 + 20 * 25000 + 3 * (-1000)
        Assert.Equal(997000, Score());
        world.SecondBaseSlotForTheCountry();
        Assert.Equal(997000 + 7 * 30000, Score());                                      // the second base's wing counts once it has a slot
        world.NoAirData();
        Assert.Equal(0, Score());
        *world.Multiplier = 50000;
        Assert.Equal(0, Score());
    }

    [Fact]
    public void ATermIsThePlanesTimesTheStatWhileNothingOverflowsAndTheGamesExpressionBeyond()
    {
        Assert.Equal(997000L, AirScore.Term(997, 1000));
        Assert.Equal(-997000L, AirScore.Term(-997, 1000));
        Assert.Equal(90000000L * 1000000L, AirScore.Term(90000000, 1000000));            // the limits
        Assert.Equal(90000000L * 1000000L, AirScore.Term(-90000000, -1000000));
        // Beyond the limits the game's expression: the planes with 100000, the stat, over 100000, all wrapping.
        Assert.Equal(unchecked(unchecked(1000001L * 100000L) * 3) / 100000L, AirScore.Term(3, 1000001));
        Assert.Equal(unchecked(unchecked(5L * 100000L) * 90000001L) / 100000L, AirScore.Term(90000001, 5));
        Assert.Equal(unchecked(unchecked(123456789L * 100000L) * -987654321L) / 100000L, AirScore.Term(-987654321, 123456789));
    }

    /// <summary>
    /// The game asks the air data through the calls at +0x35 and +0x4D (both 0x7429B0), the stat through the call at
    /// +0x156 (0xFEA9C0, whose inner function reads the mission table at +0x970, the byte at +0x18, the rows of 0x278
    /// bytes and the own row at +0x390), and multiplies by the slot its imul rbx,[rip+disp32] names.
    /// </summary>
    [Fact]
    public void TheGameAsksTheAirDataAndTheStatWhereThePartReadsThem()
    {
        var image = Exe.Value;
        var at = image.FindAll(Performance.Signatures.CountryAirScore)[0];
        Assert.Equal(0x72E260, at - image.Base);
        var code = (byte*)at;
        nint Call(int offset) => (nint)(code + offset + 5 + *(int*)(code + offset + 1));
        Assert.Equal(0x7429B0, Call(0x35) - image.Base);
        Assert.Equal(Call(0x35), Call(0x4D));
        var stat = (byte*)Call(0x156);
        Assert.Equal(0xFEA9C0, (nint)stat - image.Base);
        var inner = (byte*)(stat + 0x8D + 5 + *(int*)(stat + 0x8E));                    // FEA9C0's call: 0xFEAA70
        Assert.Equal(0xFEAA70, (nint)inner - image.Base);
        Assert.Equal(0x970, *(int*)(inner + 0x8A));                                     // lea rcx,[rsi+970h]
        Assert.Equal(0x390, *(int*)(inner + 0xA4));                                     // mov rax,[rsi+rbp*8+390h]
        var table = (byte*)(inner + 0x90 + 5 + *(int*)(inner + 0x91));                  // FEAA70's call: 0xFE84E0
        Assert.Equal(0xFE84E0, (nint)table - image.Base);
        Assert.Equal((byte)0x18, table[0x24]);                                          // movsx rdi,byte ptr [rdx+rbx+18h]
        Assert.Equal(0x278, *(int*)(table + 0x8A));                                     // imul rax,rdi,278h
        Assert.Equal((byte)0x1D, code[0x379]);                                          // imul rbx,[rip+disp32]
        Assert.Equal(0x33F2FC0, (nint)(code + 0x376 + 8 + *(int*)(code + 0x37A)) - image.Base);
    }
}
