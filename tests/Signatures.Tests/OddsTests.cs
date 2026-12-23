using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;

namespace Signatures.Tests;

/// <summary>
/// The NDefines RVAs Odds reads are pinned to 1.20.2.1. The file holds no values there (Lua fills them at run time), so a
/// pin is checked by name: the game's loader registers each define as `lea r8,[rip+define]; lea rdx,[rip+"NAME"]`.
/// </summary>
public unsafe class OddsTests
{
    private static readonly string GameDir = typeof(OddsTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "HOI4Dir").Value!;

    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(GameDir, "hoi4.exe")));

    private static readonly byte[] LeaR8 = [0x4C, 0x8D, 0x05], LeaRdx = [0x48, 0x8D, 0x15]; // lea r8 / rdx,[rip+disp32]

    [Theory]
    [InlineData("BASE_CHANCE_TO_AVOID_HIT", AiAssist.AiAssist.BaseAvoidRva)]
    [InlineData("CHANCE_TO_AVOID_HIT_AT_NO_DEF", AiAssist.AiAssist.NoDefAvoidRva)]
    [InlineData("BASE_FORT_PENALTY", AiAssist.AiAssist.FortPenaltyRva)]
    [InlineData("RIVER_CROSSING_PENALTY", AiAssist.AiAssist.RiverRva)]
    [InlineData("RIVER_CROSSING_PENALTY_LARGE", AiAssist.AiAssist.LargeRiverRva)]
    public void PinnedRvaIsRegisteredUnderItsDefineName(string name, int rva)
    {
        var image = Game.Value;
        // The mapped exe as one span, an index being an RVA.
        var exe = new ReadOnlySpan<byte>((void*)image.Base, *(int*)(image.Base + *(int*)(image.Base + 0x3C) + 0x50)); // SizeOfImage
        var want = Encoding.ASCII.GetBytes(name + "\0");
        var (found, from) = (false, 0);
        while (!found && exe[from..].IndexOf(LeaR8) is var next && next >= 0) // every lea r8,[rip+...]
        {
            var at = from + next;
            from = at + 1;
            if (at + 24 > exe.Length) break;
            if (at + 7 + MemoryMarshal.Read<int>(exe[(at + 3)..]) != rva || !exe[(at + 7)..].StartsWith(LeaRdx)) continue; // ...+define; lea rdx,[rip+...
            found = exe[(at + 14 + MemoryMarshal.Read<int>(exe[(at + 10)..]))..].StartsWith(want); // ...+"NAME"]
        }
        Assert.True(found, $"hoi4.exe doesn't register {name} at RVA 0x{rva:X}: re-locate it (plugins\\AiAssist\\Odds.cs)");
    }
}
