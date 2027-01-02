using System.Numerics;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The strength ratio on paper against arithmetic without limits, and the leaf as the installed game has it.
/// </summary>
public unsafe class StrengthRatioTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    /// <summary>
    /// The ratio as arithmetic without limits has it: nothing without a maximum; 100000 for the three values the leaf
    /// tests for (the greatest and the two least a 64-bit signed number can be), where its product check's unsigned
    /// comparison comes out true; else the product's low 64 bits over the maximum, cut toward zero and kept at 100000 at most.
    /// </summary>
    private static long Model(long maximum, long current)
    {
        if (maximum <= 0) return 0;
        if (current is long.MaxValue or long.MinValue or long.MinValue + 1) return 100000;
        var wrapped = unchecked((long)(ulong)((BigInteger)current * 100000 & ulong.MaxValue));
        var share = wrapped / maximum;
        return share < 100000 ? share : 100000;
    }

    [Fact]
    public void WhatUnboundedArithmeticGivesIsGiven()
    {
        var random = new Random(23);
        long[] edges = [long.MinValue, -100000, -1, 0, 1, 99999, 100000, 100001, 92233720368546, 92233720368547, 92233720368548, long.MaxValue];
        foreach (var maximum in edges)
            foreach (var current in edges)
                Assert.Equal(Model(maximum, current), StrengthRatio.Ratio(maximum, current));
        for (var i = 0; i < 100000; i++)
        {
            var maximum = random.Next(0, 3) switch { 0 => random.NextInt64(long.MinValue, 0), 1 => random.Next(1, 100000), _ => random.NextInt64(1, long.MaxValue) };
            var current = random.Next(0, 4) switch { 0 => random.NextInt64(long.MinValue, long.MaxValue), 1 => random.Next(0, 100000), 2 => random.NextInt64(92233720368540, 92233720368560), _ => maximum + random.Next(-5, 6) };
            Assert.Equal(Model(maximum, current), StrengthRatio.Ratio(maximum, current));
        }
        Assert.Equal(0, StrengthRatio.Ratio(0, 5));
        Assert.Equal(100000, StrengthRatio.Ratio(1000, 1000));
        Assert.Equal(50000, StrengthRatio.Ratio(1000, 500));
        Assert.Equal(33333, StrengthRatio.Ratio(3, 1)); // 100000 / 3, cut toward zero
        Assert.Equal(100000, StrengthRatio.Ratio(1, long.MaxValue)); // the three the leaf tests for
        Assert.Equal(100000, StrengthRatio.Ratio(1, long.MinValue));
        Assert.Equal(100000, StrengthRatio.Ratio(1, long.MinValue + 1));
        Assert.Equal(unchecked(92233720368548L * 100000L), StrengthRatio.Ratio(1, 92233720368548)); // a product past 64 bits wraps: no test catches it
        Assert.Equal(-100000, StrengthRatio.Ratio(1000, -1000));
    }

    [Fact]
    public void TheLeafIsWhereTheInstalledGameHasIt()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.StrengthRatio)[0];
        Assert.Equal(image.Base + 0xFFBE00, at);
        Assert.Equal((0L, 0L), image.Function(at)); // no unwind information: a leaf
        // add rax,rdx; cmp rax,0FFFFFFFFFFFFFFFCh; ja; imul rax,rdx,186A0h; cqo; idiv r8; jmp; mov eax,0FFFFFFFFh; mov ecx,186A0h;
        // cmp rax,rcx; cmovl rcx,rax; mov rax,r9; mov [r9],rcx; ret
        Assert.Equal("4803C24883F8FC770E4869C2A0860100489949F7F8EB05B8FFFFFFFFB9A0860100483BC1480F4CC8498BC1498909C3",
            Convert.ToHexString(new ReadOnlySpan<byte>((void*)(at + 40), 0x57 - 40)));
        Assert.Equal((byte)0xCC, *(byte*)(at + 0x57));
        Assert.Equal([image.Base + 0xC8D2ED, image.Base + 0xC98666], image.Callers(at));
    }
}
