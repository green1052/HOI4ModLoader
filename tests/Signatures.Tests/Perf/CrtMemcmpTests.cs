using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;
using Reloaded.Assembler;

namespace Signatures.Tests.Perf;

/// <summary>The CRT's memcmp: the function has the shape the patch needs, and the code over its first bytes compares as the CRT does from every size and place of the first difference, reading nothing past either range.</summary>
[Collection("Fasm")]
public class CrtMemcmpTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [DllImport("kernel32.dll")]
    private static unsafe extern bool VirtualProtect(void* address, nuint size, uint protect, out uint old);

    [Fact]
    public unsafe void TheFunctionHasTheShapeThePatchNeeds()
    {
        var hit = Assert.Single(Game.Value.FindAll(Performance.Signatures.CrtMemcmp));
        Assert.True(CrtMemcmp.Shaped((byte*)hit));
    }

    [Fact]
    public unsafe void TheCodeComparesAsTheCrtDoesFromEverySizeAndPlaceOfTheFirstDifference()
    {
        using var assembler = new Assembler();
        var compare = (delegate* unmanaged<byte*, byte*, nint, int>)JitCode.Commit(assembler.Assemble(CrtMemcmp.Code, 64), Frame.Leaf);
        var page = (nuint)Environment.SystemPageSize;
        // Two ranges that end where their page ends, each followed by a page that may not be read.
        var blockA = (byte*)NativeMemory.AlignedAlloc(page * 2, page);
        var blockB = (byte*)NativeMemory.AlignedAlloc(page * 2, page);
        try
        {
            Assert.True(VirtualProtect(blockA + page, page, 0x01, out _)); // PAGE_NOACCESS
            Assert.True(VirtualProtect(blockB + page, page, 0x01, out _));
            foreach (var (low, high) in new[] { (0, 0), (1, 0), (0, 1), (0xFF, 0), (0, 0xFF), (0x7F, 0x80) })
                for (var n = 0; n <= 400; n++)
                {
                    var a = blockA + page - (nuint)n;
                    var b = blockB + page - (nuint)n;
                    NativeMemory.Fill(a, (nuint)n, 0x5A);
                    NativeMemory.Fill(b, (nuint)n, 0x5A);
                    Assert.Equal(0, compare(a, b, n));
                    foreach (var k in new[] { 0, 1, 7, 8, 15, 16, 17, 31, 32, 63, 64, 65, n / 2, n - 1, n - 8, n - 16, n - 17, n - 32 }.Where(k => k >= 0 && k < n).Distinct())
                    {
                        a[k] = (byte)low;
                        b[k] = (byte)high;
                        Assert.Equal(low < high ? -1 : low > high ? 1 : 0, compare(a, b, n)); // the first difference at k, the CRT's own answer
                        Assert.Equal(-(low < high ? -1 : low > high ? 1 : 0), compare(b, a, n));
                        a[k] = 0x5A;
                        b[k] = 0x5A;
                    }
                }
        }
        finally
        {
            VirtualProtect(blockA + page, page, 0x04, out _); // readable again before the free
            VirtualProtect(blockB + page, page, 0x04, out _);
            NativeMemory.AlignedFree(blockA);
            NativeMemory.AlignedFree(blockB);
        }
    }
}
