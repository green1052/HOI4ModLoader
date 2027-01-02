using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A task force composition's steps on paper and in the installed game: the subtraction's rule and taking, whether
/// anything is left, the missing composition's overlap with an available one as the game's overlap answers it (the
/// entries of sub-role 0 standing for their role included), and what the three functions call and read.
/// </summary>
public unsafe class TaskForceCompositionTests
{
    private static TaskForceComposition.Entry E(int role, int sub, int rule, int count) => new() { Role = role, Sub = sub, Rule = rule, Count = count };

    private static int[] Counts(TaskForceComposition.Entry[] entries) => entries.Select(e => e.Count).ToArray();

    private static bool Overlaps(TaskForceComposition.Entry[] wanted, TaskForceComposition.Entry[] current, TaskForceComposition.Entry[] available) =>
        TaskForceComposition.MissingOverlap(wanted, current, available);

    [Fact]
    public void AnEntryTakesFromThoseOfItsRoleItsRuleLets()
    {
        var lhs = new[] { E(1, 1, -1, 5), E(1, 2, -1, 3), E(2, 0, -1, 4), E(3, 5, 2, 7), E(3, 5, -1, 2) };
        TaskForceComposition.SubtractInPlace(lhs, []);
        Assert.Equal(new[] { 5, 3, 4, 7, 2 }, Counts(lhs));

        // An entry of sub-role 0 takes from every entry of its role, up to what it wants from each, and stops once it has all it wants.
        lhs = [E(1, 1, -1, 5), E(1, 2, -1, 3), E(2, 0, -1, 4), E(3, 5, 2, 7), E(3, 5, -1, 2)];
        TaskForceComposition.SubtractInPlace(lhs, [E(1, 0, -1, 6)]);
        Assert.Equal(new[] { 0, 2, 4, 7, 2 }, Counts(lhs));

        // A rule of -1 lets any sub-role; a rule names the one to meet, as the entry's own sub-role does too when it is not 0.
        lhs = [E(3, 5, 2, 7), E(3, 5, -1, 2), E(3, 2, -1, 9)];
        TaskForceComposition.SubtractInPlace(lhs, [E(3, 0, 2, 4)]);
        Assert.Equal(new[] { 7, 2, 5 }, Counts(lhs));
        lhs = [E(3, 5, 2, 7), E(3, 5, -1, 2), E(3, 2, -1, 9)];
        TaskForceComposition.SubtractInPlace(lhs, [E(3, 9, 2, 4)]);
        Assert.Equal(new[] { 7, 2, 9 }, Counts(lhs));

        // A sub-role that is not 0 meets one that is not 0 only when they are the same.
        lhs = [E(3, 5, 2, 7), E(3, 5, -1, 2)];
        TaskForceComposition.SubtractInPlace(lhs, [E(3, 9, 5, 3)]);
        Assert.Equal(new[] { 7, 2 }, Counts(lhs));
        lhs = [E(3, 5, 2, 7), E(3, 5, -1, 2)];
        TaskForceComposition.SubtractInPlace(lhs, [E(3, 5, -1, 3)]);
        Assert.Equal(new[] { 4, 2 }, Counts(lhs));

        // The same key twice: the first gives what it has, the second the rest.
        lhs = [E(1, 1, -1, 2), E(1, 1, -1, 2), E(1, 1, -1, 2)];
        TaskForceComposition.SubtractInPlace(lhs, [E(1, 1, -1, 3)]);
        Assert.Equal(new[] { 0, 1, 2 }, Counts(lhs));

        // An entry with nothing gives nothing, and the walk goes on to the next of the key.
        lhs = [E(1, 1, -1, 0), E(1, 1, -1, 2)];
        TaskForceComposition.SubtractInPlace(lhs, [E(1, 1, -1, 3)]);
        Assert.Equal(new[] { 0, 0 }, Counts(lhs));
    }

    [Fact]
    public void SomethingRemainsWhenAnEntryHasLeftAfterTheSubtraction()
    {
        Assert.False(TaskForceComposition.AnyRemaining([], [E(1, 1, -1, 3)]));
        Assert.False(TaskForceComposition.AnyRemaining([E(1, 1, -1, 3)], [E(1, 1, -1, 3), E(2, 0, -1, 9)]));
        Assert.True(TaskForceComposition.AnyRemaining([E(1, 1, -1, 3)], [E(1, 1, -1, 2)]));
        Assert.True(TaskForceComposition.AnyRemaining([E(1, 1, -1, 3), E(2, 0, -1, 1)], [E(1, 0, -1, 9)]));
        Assert.False(TaskForceComposition.AnyRemaining([E(1, 1, -1, 3), E(2, 0, -1, 1)], [E(1, 0, -1, 9), E(2, 7, -1, 4)]));
    }

    [Fact]
    public void TheMissingOverlapsTheAvailableAsTheGamesOverlapAnswers()
    {
        // Nothing wanted, nothing available, or nothing missing: no.
        Assert.False(Overlaps([], [], [E(1, 1, -1, 3)]));
        Assert.False(Overlaps([E(1, 1, -1, 3)], [], []));
        Assert.False(Overlaps([E(1, 1, -1, 3)], [E(1, 1, -1, 3)], [E(1, 1, -1, 3)]));

        // The same role and sub-role: the available count covers the missing one, or is below it; not when it is 0, nor another role or sub-role.
        Assert.True(Overlaps([E(1, 1, -1, 5)], [E(1, 1, -1, 2)], [E(1, 1, -1, 3)]));
        Assert.True(Overlaps([E(1, 1, -1, 5)], [E(1, 1, -1, 2)], [E(1, 1, -1, 2)]));
        Assert.True(Overlaps([E(1, 1, -1, 5)], [E(1, 1, -1, 2)], [E(1, 1, -1, 1)]));
        Assert.False(Overlaps([E(1, 1, -1, 5)], [E(1, 1, -1, 2)], [E(1, 1, -1, 0)]));
        Assert.False(Overlaps([E(1, 1, -1, 3)], [E(1, 1, -1, 1)], [E(2, 2, -1, 9)]));
        Assert.False(Overlaps([E(1, 1, -1, 3)], [E(1, 1, -1, 1)], [E(1, 2, -1, 9)]));

        // A missing entry of sub-role 0 stands for any of its role: the available entries of the role cover it after the walk,
        // while the walk passes them before the next missing one, and under a later missing entry of the same sub-role.
        Assert.True(Overlaps([E(1, 0, -1, 4)], [], [E(1, 5, -1, 2), E(1, 6, -1, 3)]));
        Assert.False(Overlaps([E(1, 0, -1, 4)], [], [E(1, 5, -1, 0)]));
        Assert.False(Overlaps([E(1, 0, -1, 4)], [], [E(2, 0, -1, 9)]));
        Assert.True(Overlaps([E(3, 0, -1, 4), E(5, 1, -1, 1)], [], [E(3, 9, -1, 2), E(5, 1, -1, 1)]));
        Assert.False(Overlaps([E(3, 0, -1, 4), E(5, 1, -1, 1)], [E(5, 1, -1, 1)], [E(3, 9, -1, 0), E(5, 1, -1, 1)]));
        Assert.True(Overlaps([E(3, 0, -1, 4), E(3, 5, -1, 1)], [], [E(3, 5, -1, 3)]));
        Assert.True(Overlaps([E(3, 0, -1, 4), E(3, 5, -1, 1)], [], [E(3, 5, -1, 1)]));
        Assert.False(Overlaps([E(3, 0, -1, 4), E(3, 5, -1, 1)], [], [E(3, 5, -1, 0)]));

        // Too many to keep on the stack: the game's own.
        Assert.False(Overlaps(new TaskForceComposition.Entry[65], [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() => TaskForceComposition.MissingOverlap(new TaskForceComposition.Entry[65], [], [E(1, 1, -1, 1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => TaskForceComposition.AnyRemaining(new TaskForceComposition.Entry[65], []));

        // A role of 0 is remembered for the walk but not after it.
        Assert.True(Overlaps([E(0, 0, -1, 3), E(1, 0, -1, 1)], [], [E(0, 5, -1, 2), E(1, 0, -1, 1)]));
        Assert.False(Overlaps([E(0, 0, -1, 3)], [], [E(0, 5, -1, 2)]));
    }

    [Fact]
    public void WhatTheThreeFunctionsCallAndReadIsCodeAndDataOfTheInstalledGame()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var (subtract, check, find) = (image.FindAll(Performance.Signatures.TfCompositionSubtract)[0], image.FindAll(Performance.Signatures.TfMissionCheck)[0], image.FindAll(Performance.Signatures.TfReinforcementSearch)[0]);
        var (a, b, c) = (image.Function(subtract), image.Function(check), image.Function(find));
        Assert.Equal(image.Base + 0x1A26A90, a.Begin);
        Assert.Equal(image.Base + 0x1043280, b.Begin);
        Assert.Equal(image.Base + 0x103A850, c.Begin);
        var l = TaskForceComposition.Read(image, (subtract, a.Begin, a.End), (check, b.Begin, b.End), (find, c.Begin, c.End));
        Assert.Equal(image.Base + 0x11F940, l.ArrayInit);
        Assert.Equal(image.Base + 0x2A07F48, l.VTable);
        Assert.Equal(image.Base + 0x1A264B0, l.Emplace);
        Assert.Equal(image.Base + 0xDD6E40, l.Holder);
        Assert.Equal(image.Base + 0x1A27370, l.IsEmpty);
        Assert.Equal(image.Base + 0xDC34B0, l.FleetDisabled);
        Assert.Equal(image.Base + 0xD89E10, l.FleetTaskForces);
        Assert.Equal(image.Base + 0xDDBA80, l.AutoReinforce);
        Assert.Equal(image.Base + 0xC55840, l.Orders);
        Assert.Equal(image.Base + 0x1A279F0, l.Overlap);
        Assert.Equal(image.Base + 0x369FFD1, l.Assert);
        Assert.Equal(1.5f, l.Growth);
        foreach (var code in new[] { l.ArrayInit, l.Emplace, l.Holder, l.IsEmpty, l.FleetDisabled, l.FleetTaskForces, l.AutoReinforce, l.Orders, l.Overlap })
            Assert.True(image.InCode(code, 1));
    }
}
