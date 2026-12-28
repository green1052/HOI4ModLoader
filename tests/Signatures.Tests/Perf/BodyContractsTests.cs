using System.Reflection;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The body contracts: every function a signature of the plugin hits has its two hashes in the table, as the
/// installed game has them (the test writes the table when HOI4_WRITE_CONTRACTS is 1); the hashes let what moves in
/// a new build alone and follow a field that moved; and a refusing contract keeps a lookup from handing out its hit.
/// </summary>
public class BodyContractsTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    /// <summary>The table as the installed game has it: a line for every function a signature hits (a hit outside every function has none).</summary>
    private static string Table()
    {
        var lines = new List<string>();
        foreach (var field in typeof(Performance.Performance).Assembly.GetTypes().SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                     .Where(f => f.IsDefined(typeof(SignatureAttribute))))
        {
            var signature = field.GetCustomAttribute<SignatureAttribute>()!;
            var pattern = (string)field.GetRawConstantValue()!;
            foreach (var hit in Game.Value.FindAll(pattern, signature.Count, signature.Anchor))
            {
                var (begin, end) = Game.Value.Function(hit);
                if (begin == 0) continue;
                var (offsets, code) = BodyContracts.Hashes(Game.Value.Code(begin, end), (ulong)begin);
                lines.Add($"        (\"{field.Name}\", 0x{BodyContracts.Pattern(pattern):X16}L, 0x{offsets:X16}L, 0x{code:X16}L),");
            }
        }
        return "// Generated from the installed hoi4.exe by BodyContractsTests (HOI4_WRITE_CONTRACTS=1): do not edit.\n"
               + "// A signature's name, its pattern's hash, the hash of the field offsets its function reads, and of its instructions.\n"
               + "namespace Performance;\n\ninternal static partial class BodyContracts\n{\n"
               + "    private static readonly (string Name, ulong Pattern, ulong Offsets, ulong Code)[] Contracts =\n    [\n"
               + string.Join("\n", lines) + "\n    ];\n}\n";
    }

    [Fact]
    public void EveryHookedFunctionHasItsContract()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "HOI4ModLoader.slnx"))) root = root.Parent;
        var file = Path.Combine(root!.FullName, "plugins", "Performance", "BodyContracts.Table.cs");
        var table = Table();
        if (Environment.GetEnvironmentVariable("HOI4_WRITE_CONTRACTS") == "1")
        {
            File.WriteAllText(file, table.Replace("\n", "\r\n"));
            return;
        }
        Assert.Equal(table, File.ReadAllText(file).Replace("\r\n", "\n"));
    }

    [Fact]
    public void WhatMovesInANewBuildChangesNothingAndAMovedFieldChangesTheOffsets()
    {
        // call rel32; mov rax,[rcx+18h]; jmp rel32; mov rdx,[rip+8h]; mov r10,imm64; add rsp,28h; lea rax,[rcx+18h]; ret
        var code = new byte[]
        {
            0xE8, 0x10, 0x20, 0x30, 0x40,
            0x48, 0x8B, 0x41, 0x18,
            0xE9, 0x00, 0x11, 0x22, 0x33,
            0x48, 0x8B, 0x15, 0x08, 0x00, 0x00, 0x00,
            0x49, 0xBA, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88,
            0x48, 0x83, 0xC4, 0x28,
            0x48, 0x8D, 0x41, 0x18,
            0xC3,
        };
        var (offsets, instructions) = BodyContracts.Hashes(code, 0x140001000);

        // Another build: every distance and address moved, and the 64-bit immediate with them.
        var moved = (byte[])code.Clone();
        moved[1] = 0x7F; moved[11] = 0x99; moved[18] = 0xF0; moved[23] = 0xAA; moved[30] = 0xBB;
        Assert.Equal((offsets, instructions), BodyContracts.Hashes(moved, 0x7FF800001000));

        // A field that moved: mov rax,[rcx+20h].
        var field = (byte[])code.Clone();
        field[8] = 0x20;
        var (otherOffsets, otherInstructions) = BodyContracts.Hashes(field, 0x140001000);
        Assert.NotEqual(offsets, otherOffsets);
        Assert.NotEqual(instructions, otherInstructions);

        // Another instruction on the same field: mov rax,[rcx+18h] read with lea: the offsets are the same.
        var read = (byte[])code.Clone();
        read[6] = 0x8D;
        var (sameOffsets, otherRead) = BodyContracts.Hashes(read, 0x140001000);
        Assert.Equal(offsets, sameOffsets);
        Assert.NotEqual(instructions, otherRead);

        // The offsets are the displacements alone: two returns have none, like nothing at all; the code keeps the
        // instruction lengths: two returns are not one.
        var (none, twice) = BodyContracts.Hashes([0xC3, 0xC3], 0x1000);
        Assert.Equal(BodyContracts.Hashes([], 0x1000).Offsets, none);
        Assert.NotEqual(BodyContracts.Hashes([0xC3], 0x1000).Code, twice);
    }

    [Fact]
    public void ARefusingContractKeepsItsHitBack()
    {
        const string pattern = "81 C2 78 A4 6A D7"; // MD5's first constant: in the game, and no plugin's signature
        Assert.Single(Game.Value.FindAll(pattern));
        try
        {
            Sig.BodyContract = (p, _) => p != pattern;
            var game = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
            var error = Assert.Throws<InvalidOperationException>(() => game.FindAll(pattern));
            Assert.Contains("body contract", error.Message);
            Assert.Equal(error.Message, Assert.Throws<InvalidOperationException>(() => game.FindAll(pattern)).Message); // remembered, not searched again
            Assert.Single(Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")).FindAll(Performance.Signatures.Md5Transform)); // any other pattern goes through
        }
        finally { Sig.BodyContract = null; }
    }
}
