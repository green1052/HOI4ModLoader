using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A reinforcement handler's hourly update on made-up data and in the installed game: a request's duration, a pool
/// that is all zero and a unit short of no manpower are what the game's own code makes of them; and what the detour
/// reads and calls is code and data.
/// </summary>
public unsafe class ReinforcementTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [Fact]
    public void ADurationIsTheUnitsAtLeastOneAndAtMostTheLongest()
    {
        Assert.Equal(100000, Reinforcement.Duration(0, 900000));
        Assert.Equal(100000, Reinforcement.Duration(-5, 900000));
        Assert.Equal(100000, Reinforcement.Duration(99999, 900000));
        Assert.Equal(100000, Reinforcement.Duration(100000, 900000));
        Assert.Equal(250000, Reinforcement.Duration(250000, 900000));
        Assert.Equal(900000, Reinforcement.Duration(1000000, 900000));
        Assert.Equal(long.MaxValue, Reinforcement.Duration(long.MaxValue, long.MaxValue));
        // A longest one under 100000 caps only a duration that is not under it.
        Assert.Equal(100000, Reinforcement.Duration(99999, 50000));
        Assert.Equal(100000, Reinforcement.Duration(60000, 50000));
        Assert.Equal(50000, Reinforcement.Duration(100000, 50000));
    }

    [Fact]
    public void APoolIsAllZeroWhenEveryAmountIsAndWhenItHasNoEntry()
    {
        var memory = (nint)NativeMemory.AllocZeroed(0x80);
        try
        {
            // Entries of 16 bytes: a type, then its amount at 8.
            Assert.True(Reinforcement.AllZero(memory, 0));
            Assert.True(Reinforcement.AllZero(memory, -1));
            *(nint*)memory = 0x11000; // a type alone does not count
            Assert.True(Reinforcement.AllZero(memory, 2));
            *(long*)(memory + 0x08) = 1;
            Assert.False(Reinforcement.AllZero(memory, 3));
            *(long*)(memory + 0x08) = 0;
            *(long*)(memory + 0x28) = -1;
            Assert.False(Reinforcement.AllZero(memory, 3));
            *(long*)(memory + 0x28) = 0;
            *(long*)(memory + 0x78) = 5; // past the count
            Assert.True(Reinforcement.AllZero(memory, 3));
        }
        finally { NativeMemory.Free((void*)memory); }
    }

    [Fact]
    public void AUnitIsShortOfNoManpowerWhenNothingIsWantedOrTheCurrentCoversTheOneWanted()
    {
        var memory = (nint)NativeMemory.AllocZeroed(0x800);
        try
        {
            var pool = memory + 0x3D0;
            var wanted = memory + 0x600; // entries of 8 bytes: a tag, then an amount
            var current = memory + 0x700;
            Assert.False(Reinforcement.NoManpowerDeficit(0));
            // Nothing wanted, whether entries are counted or not.
            Assert.True(Reinforcement.NoManpowerDeficit(memory));
            *(int*)(pool + 0x3C) = -3;
            Assert.True(Reinforcement.NoManpowerDeficit(memory));
            // One wanted: with no current entries, only an amount of 0 or less lacks nothing.
            *(nint*)(pool + 0x30) = wanted;
            *(int*)(pool + 0x3C) = 1;
            *(int*)(wanted + 4) = 500;
            Assert.False(Reinforcement.NoManpowerDeficit(memory));
            *(int*)(wanted + 4) = 0;
            Assert.True(Reinforcement.NoManpowerDeficit(memory));
            *(int*)(wanted + 4) = -1;
            Assert.True(Reinforcement.NoManpowerDeficit(memory));
            // One current entry of the wanted tag: its amount must not be below the wanted one.
            *(int*)(wanted + 4) = 500;
            *(nint*)(pool + 0x10) = current;
            *(int*)(pool + 0x1C) = 1;
            *(int*)current = 7;
            *(int*)(wanted + 0) = 7;
            *(int*)(current + 4) = 499;
            Assert.False(Reinforcement.NoManpowerDeficit(memory));
            *(int*)(current + 4) = 500;
            Assert.True(Reinforcement.NoManpowerDeficit(memory));
            *(int*)(current + 4) = 501;
            Assert.True(Reinforcement.NoManpowerDeficit(memory));
            // The amounts are taken as the game subtracts them, wrapping.
            *(int*)(wanted + 4) = int.MinValue;
            *(int*)(current + 4) = 1;
            Assert.False(Reinforcement.NoManpowerDeficit(memory));
            *(int*)(wanted + 4) = int.MaxValue;
            *(int*)(current + 4) = int.MinValue;
            Assert.True(Reinforcement.NoManpowerDeficit(memory));
            // Another tag first, no current entries, two wanted, or none where one is counted: the game's to say.
            *(int*)(wanted + 4) = 0;
            *(int*)current = 8;
            Assert.False(Reinforcement.NoManpowerDeficit(memory));
            *(int*)current = 7;
            *(nint*)(pool + 0x10) = 0;
            Assert.False(Reinforcement.NoManpowerDeficit(memory));
            *(nint*)(pool + 0x10) = current;
            *(int*)(pool + 0x3C) = 2;
            Assert.False(Reinforcement.NoManpowerDeficit(memory));
            *(int*)(pool + 0x3C) = 1;
            *(nint*)(pool + 0x30) = 0;
            Assert.False(Reinforcement.NoManpowerDeficit(memory));
        }
        finally { NativeMemory.Free((void*)memory); }
    }

    [Fact]
    public void WhatTheUpdateReadsAndCallsIsCodeAndDataOfTheInstalledGame()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.ReinforcementHourlyUpdate)[0];
        var l = Reinforcement.Read(at);
        foreach (var global in new[] { l.Assert, l.GameState, l.MaxDuration, l.Step }) Assert.True(image.InData(global, 8));
        var calls = new[] { l.CanUpdate, l.Country, l.Logistics, l.Equipment, l.CheckEmpty, l.OnEmpty, l.Manpower, l.DeliverUpgrade, l.Ratio, l.DeliverLogistics, l.DeliverUnit, l.Reset };
        foreach (var call in calls) Assert.True(image.InCode(call, 1));
        Assert.Equal(calls.Length, calls.Distinct().Count());
        Assert.NotEqual(l.MaxDuration, l.Step);
        Assert.True(l.ManpowerSkip);
    }
}
