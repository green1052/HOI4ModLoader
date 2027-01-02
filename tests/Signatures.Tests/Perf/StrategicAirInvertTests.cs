using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The strategic air's hourly worker on paper: the turned-around loops give the flags the game's own loops give; and where in the game the worker is.</summary>
public unsafe class StrategicAirInvertTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private const int RegionCount = 4, Countries = 200, MostWings = 12;

    private sealed record Wing(int Set, int Byte, int Owner, int[] Targets);

    /// <summary>A random world: regions with wings over the countries, their flags set at random; built from a seed twice, once for the game's loops and once for the part's.</summary>
    private sealed class World : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(0x20000);
        private readonly byte[][] _flags;
        internal readonly nint Function;
        internal readonly int Step;
        internal readonly Wing[][] Wings;

        internal World(Random random)
        {
            var m = _memory;
            Function = m;
            Step = random.Next(1, 150);
            var regions = Wings = new Wing[RegionCount][];
            _flags = new byte[regions.Length][];
            var state = m + 0x100; var array = m + 0x200; var regionPointers = (nint*)(m + 0x300);
            *(nint*)(Function + 8) = state; *(int*)(state + 0x18) = Countries; *(int*)(state + 0x20) = Step; *(nint*)(state + 0x28) = array;
            *(nint*)array = (nint)regionPointers; *(int*)(array + 0xC) = regions.Length;
            for (var r = 0; r < regions.Length; r++)
            {
                var region = m + 0x1000 + 0x100 * r;
                regionPointers[r] = region;
                regions[r] = new Wing[random.Next(0, MostWings + 1)];
                *(nint*)(region + 0xB0) = m + 0x2000 + 0x100 * r; *(int*)(region + 0xBC) = regions[r].Length;
                *(nint*)(region + 0xE0) = m + 0x10000 + 0x3000 * r;
                _flags[r] = new byte[Countries];
                for (var c = 0; c < Countries; c++) *(byte*)(m + 0x10000 + 0x3000 * r + c * 0xA0L + 0x9A) = _flags[r][c] = (byte)(random.Next(3) == 0 ? 1 : 0);
                for (var w = 0; w < regions[r].Length; w++)
                {
                    var wing = new Wing(random.Next(0, 5) == 0 ? 0 : random.Next(1, 100), random.Next(0, 256), random.Next(0, Countries + 5), new int[random.Next(0, 6)]);
                    for (var t = 0; t < wing.Targets.Length; t++) wing.Targets[t] = random.Next(-5, Countries + 10);
                    regions[r][w] = wing;
                    var at = m + 0x4000 + 0x1000 * r + 0x80 * w;
                    ((nint*)(m + 0x2000 + 0x100 * r))[w] = at;
                    *(int*)(at + 0x14) = wing.Set; ((byte*)at)[0x12] = (byte)wing.Byte;
                    *(nint*)(at + 0x30) = m + 0x8000 + 0x80 * w + 0x800 * r; *(int*)(m + 0x8000 + 0x80 * w + 0x800 * r + 0x60) = wing.Owner;
                    *(nint*)(at + 0x58) = m + 0xC000 + 0x100 * w + 0x1000 * r; *(int*)(at + 0x64) = wing.Targets.Length;
                    for (var t = 0; t < wing.Targets.Length; t++) *(int*)(m + 0xC000 + 0x100 * w + 0x1000 * r + 8L * t) = wing.Targets[t];
                }
            }
        }

        /// <summary>The game's own loops: for each country of the chunk, each region in turn, its first wing that names the country.</summary>
        internal void TheGame()
        {
            var cursor = 0;
            int start;
            while ((start = (cursor += Step) - Step) < Countries)
            {
                var stop = Math.Min(start + Step, Countries);
                for (var c = start; c < stop; c++)
                    for (var r = 0; r < Wings.Length; r++)
                    {
                        if (_flags[r][c] != 0) continue;
                        foreach (var wing in Wings[r])
                        {
                            if (wing.Set == 0 || wing.Owner == c) continue;
                            if (Array.IndexOf(wing.Targets, c) < 0) continue;
                            _flags[r][c] = (byte)(~wing.Byte & 1);
                            break;
                        }
                    }
            }
        }

        internal byte[] FlagsOf(int region)
        {
            var flags = new byte[Countries];
            for (var c = 0; c < Countries; c++) flags[c] = *(byte*)(_memory + 0x10000 + 0x3000 * region + c * 0xA0L + 0x9A);
            return flags;
        }
        internal byte[] Flags => _flags.SelectMany(f => f).ToArray();
        public void Dispose() => NativeMemory.Free((void*)_memory);
    }

    [Fact]
    public void TheTurnedAroundLoopsGiveTheFlagsTheGamesOwnLoopsGive()
    {
        for (var seed = 1; seed <= 12; seed++)
        {
            using var game = new World(new Random(seed));
            using var part = new World(new Random(seed));
            game.TheGame();
            StrategicAirInvert.Update(part.Function);
            for (var r = 0; r < RegionCount; r++)
            {
                var wanted = game.Flags.Skip(r * Countries).Take(Countries).ToArray();
                var got = part.FlagsOf(r);
                for (var c = 0; c < Countries; c++)
                    Assert.True(wanted[c] == got[c], $"seed {seed}, region {r}, country {c}: the game's loops give {wanted[c]}, the part's {got[c]}");
            }
        }
    }

    /// <summary>The worker is the function whose first bytes the pattern names (0xCC80E0): its state comes from the function object's +0x8, the chunk from a lock xadd of the state's +0x20, and the writes go to the country data at +0xE0 of the region.</summary>
    [Fact]
    public void TheWorkerIsWhereThePatternNamesIt()
    {
        var image = Exe.Value;
        var at = image.FindAll(Performance.Signatures.StrategicAirWorker)[0];
        Assert.Equal(0xCC80E0, at - image.Base);
        var code = (byte*)at;
        Assert.Equal((byte)8, code[0xB]);                                                // mov rcx,[rcx+8]
        Assert.Equal(0xCC8190, (nint)(code + 0xB0) - image.Base);                      // cmp byte ptr [rax+r12+9Ah],0
        Assert.Equal((byte)0x9A, code[0xB4]);                                            // the disp32 of the test
        Assert.Equal(0xE0, *(int*)(code + 0xAC));                                        // mov rax,[r15+0E0h]
    }
}
