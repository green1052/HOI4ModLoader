using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The unit types' match on paper: what the game's own comparisons give, with the two category functions replaced by
/// fixed answers; and what the match reads is code of the installed game.
/// </summary>
public unsafe class SubUnitMatchTests
{
    private const int Archetype = 0x540, Parent = 0x550;
    private static ulong _unit;

    private static ulong Bits(int id) => id >= 1000 && id < 1064 ? 1UL << (id - 1000) : 0;
    [UnmanagedCallersOnly] private static ulong IdMask(int id) => Bits(id);
    [UnmanagedCallersOnly] private static ulong UnitMask(nint subUnit) => _unit;

    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    /// <summary>The game's own comparisons over the list, one entry at a time.</summary>
    private static byte Model(int own, int archId, int parentId, int[] data, ulong unit)
    {
        foreach (var d in data) if (d == own || d == archId || d == parentId) return 1;
        foreach (var d in data) if ((Bits(d) & unit) != 0) return 1;
        return 0;
    }

    [Fact]
    public void TheAnswerIsWhatTheGamesOwnComparisonsGive()
    {
        var random = new Random(29);
        var subUnit = stackalloc byte[0x600];
        var arch = stackalloc byte[0x600];
        var parent = stackalloc byte[0x600];
        var list = stackalloc byte[0x10];
        var data = stackalloc int[40];
        *(nint*)list = (nint)data;
        fixed (ulong* unit = &_unit)
        {
            for (var round = 0; round < 3000; round++)
            {
                var n = random.Next(-1, 41);
                *(int*)(list + 0x0C) = n;
                var own = random.Next(0, 1100);
                *(int*)(subUnit + 8) = own;
                var withArch = random.Next(0, 4) != 0;
                *(nint*)(subUnit + Archetype) = withArch ? (nint)arch : 0;
                var archId = withArch ? random.Next(0, 1100) : own;
                *(int*)(arch + 8) = archId;
                var withParent = withArch && random.Next(0, 4) != 0;
                *(nint*)(arch + Parent) = withParent ? (nint)parent : 0;
                var parentId = withParent ? random.Next(0, 1100) : archId;
                *(int*)(parent + 8) = parentId;
                for (var i = 0; i < 40; i++) data[i] = random.Next(0, 5) == 0 ? random.Next(0, 1100) : 1000 + random.Next(0, 64);
                *unit = random.Next(0, 3) == 0 ? 0 : (ulong)random.NextInt64(0, 1L << 64);
                var expected = n <= 0 ? (byte)0 : Model(own, archId, parentId, new Span<int>(data, n).ToArray(), *unit);
                Assert.Equal(expected, SubUnitMatch.Matches((nint)subUnit, (nint)list, Archetype, Parent, &IdMask, &UnitMask));
            }
        }
    }

    [Fact]
    public void WhatTheMatchReadsIsCodeOfTheInstalledGame()
    {
        var image = Game.Value;
        var l = SubUnitMatch.Read(image.FindAll(Performance.Signatures.SubUnitMatchesList)[0]);
        Assert.InRange(l.Archetype, 0x400, 0x800);
        Assert.InRange(l.Parent, 0x400, 0x800);
        Assert.NotEqual(l.Archetype, l.Parent);
        foreach (var call in new[] { l.IdMask, l.UnitMask }) Assert.True(image.InCode(call, 1));
        Assert.NotEqual(l.IdMask, l.UnitMask);
    }
}
