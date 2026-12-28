using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// An army's attrition on paper and in the installed game: the loss of a slot is what a draw for every slot gives,
/// with the counter moved on exactly as the game moves it; and what the detour reads and calls is code and data.
/// </summary>
public unsafe class AttritionLossTests
{
    /// <summary>
    /// The game's loss for a slot, as it behaves: the counter moves on for the slot whoever asks, and the draw is
    /// made whether or not its number decides anything.
    /// </summary>
    private static (int Lost, uint Draws) Game(long basis, long reliability, int count, uint seed, uint draws)
    {
        draws++;
        if (basis == 0 || reliability >= 100000) return (0, draws);
        var rate = AttritionLoss.MulDiv(100000 - reliability, basis);
        var loss = (ulong)rate <= 100000 && (uint)count <= 100000 ? rate * count : AttritionLoss.MulDiv(rate, (long)count * 100000);
        if ((ulong)loss < 100000) return loss == 0 ? (0, draws) : (loss > AttritionLoss.Draw(seed, draws - 1) ? 1 : 0, draws);
        var whole = (long)(int)(loss / 100000);
        var part = loss - whole * 100000;
        var draw = AttritionLoss.Draw(seed, draws - 1);
        if (part > 0 && part > draw) loss += 100000;
        var most = (long)count * 100000;
        if (loss > most) loss = most;
        return ((int)(loss / 100000), draws);
    }

    [Fact]
    public void TheDrawIsTheGamesCounterGenerator()
    {
        Assert.Equal(35034, AttritionLoss.Draw(0, 0));
        Assert.Equal(95803, AttritionLoss.Draw(1, 0));
        Assert.Equal(3433, AttritionLoss.Draw(1, 1));
        Assert.Equal(14018, AttritionLoss.Draw(0xFFFFFFFF, 5));
        Assert.Equal(45647, AttritionLoss.Draw(12345, 67));
        Assert.Equal(41140, AttritionLoss.Draw(987654321, 1000));
    }

    [Fact]
    public void ASlotLosesWhatADrawForItGivesAndTheCounterMovesOnOnce()
    {
        var random = new Random(2026);
        for (var i = 0; i < 200000; i++)
        {
            long basis = i % 10 == 0 ? 0 : i % 7 == 0 ? random.NextInt64(1, 100000) : random.NextInt64(1, 1L << 40);
            long reliability = i % 5 == 0 ? random.Next(100000, 100005) : random.NextInt64(long.MinValue / 8, 100000);
            int count = i % 3 == 0 ? random.Next(-2, 4) : random.Next(1, 200000);
            var seed = (uint)random.NextInt64(0, 1L << 32);
            var draws = (uint)random.Next(0, 1000);
            var expected = Game(basis, reliability, count, seed, draws);
            var mine = draws;
            var lost = AttritionLoss.Lost(basis, reliability, count, seed, ref mine);
            Assert.Equal((expected.Lost, expected.Draws), (lost, mine));
        }
    }

    [Fact]
    public void TheSlotsOfAnArmyDrawInTurnAndTheOnesThatCannotLoseStillDraw()
    {
        // A basis of 0 or a reliability that leaves all of it: nothing is lost, and the counter moves on all the same.
        uint draws = 7;
        Assert.Equal(0, AttritionLoss.Lost(0, 50000, 1, 99, ref draws));
        Assert.Equal(0, AttritionLoss.Lost(0, 0, 3, 99, ref draws));
        Assert.Equal(0, AttritionLoss.Lost(50000, 100000, 1, 99, ref draws));
        Assert.Equal(10u, draws);
        // A reliability that leaves everything makes the basis the rate: under one item, it is lost when it is over the draw.
        draws = 0;
        Assert.Equal(0, AttritionLoss.Lost(40000, 0, 1, 1, ref draws)); // the draw is 95803
        Assert.Equal(1, AttritionLoss.Lost(99000, 0, 1, 1, ref draws)); // the next draw is 3433
        Assert.Equal(2u, draws);
        // A rate over one item: three items of a slot of two are capped at the slot, without a draw deciding anything.
        Assert.Equal(2, AttritionLoss.Lost(150000, 0, 2, 1, ref draws));
        Assert.Equal(3u, draws);
    }

    [Fact]
    public void WhatTheAttritionReadsAndCallsIsCodeAndDataOfTheInstalledGame()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = image.FindAll(Performance.Signatures.ArmyAttrition)[0];
        var l = AttritionLoss.Read(at);
        foreach (var global in new[] { l.Mult, l.Decay, l.LossCoefficient, l.GameState, l.Log, l.Desync, l.Assert, l.DrawCount, l.DrawSeed })
            Assert.True(image.InData(global, 8));
        foreach (var call in new[] { l.TagCheck, l.TagIndex, l.Tracker, l.CheckType, l.RemoveEquipment, l.RecordLoss, l.CombatSide, l.CombatLog, l.RecordCombatLoss })
            Assert.True(image.InCode(call, 1));
        Assert.InRange(l.EquipmentReliability, 0x240, 0x480);
        Assert.InRange(l.ArmyReliability, 0x200, 0x400);
        Assert.NotEqual(l.Log, l.Desync);
        Assert.NotEqual(l.Log, l.Assert);
    }
}
