using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Signatures.Tests.Perf;

/// <summary>
/// The frame governor on paper: the shape of its hook delegates against a native function, the vertical sync flag read
/// from Present's code, and the decisions it makes from times.
/// </summary>
[Collection("Patches")] // with every other class that hooks through Patches: they share its bookkeeping
public unsafe class FrameTests
{
    // The shape of CGraphicalMap::Update: two pointers, a float, a pointer, a byte on the stack.
    [Function(CallingConventions.Microsoft)] internal delegate nint ShapeFn(nint a, nint b, float c, nint d, byte e);

    // A native function of that shape: a + b + (int) c * 1000 + d + e, in machine code.
    private static readonly byte[] Sum = [0x0F, 0xB6, 0x44, 0x24, 0x28, 0x48, 0x03, 0xCA, 0xF3, 0x48, 0x0F, 0x2C, 0xD2, 0x48, 0x69, 0xD2, 0xE8, 0x03, 0x00, 0x00, 0x48, 0x03, 0xCA, 0x49, 0x03, 0xC9, 0x48, 0x03, 0xC1, 0xC3];

    [Fact]
    public void PointersAFloatAndAStackBytePassThroughAHook()
    {
        var code = Kernel.Executable(Sum);
        Assert.NotEqual(0, code);
        var call = (delegate* unmanaged<nint, nint, float, nint, byte, nint>)code;
        Assert.Equal((nint)3012, call(1, 2, 3.5f, 4, 5));
        var previous = Patches.Owner;
        Patches.Owner = "frame test";
        try
        {
            IHook<ShapeFn>? hook = null;
            hook = Patches.Hook<ShapeFn>(code, (a, b, c, d, e) => hook!.OriginalFunction(a, b, c, d, e) + 1);
            Assert.Equal((nint)3013, call(1, 2, 3.5f, 4, 5));
            hook.Disable();
            Assert.Equal((nint)3012, call(1, 2, 3.5f, 4, 5));
        }
        finally
        {
            Patches.Revert("frame test");
            Patches.Owner = previous;
        }
    }

    // ---- the vertical sync flag, read from Present's code ----

    private static byte[] PresentCode(int compareAt = -1, int callAt = 0x1E0)
    {
        var code = new byte[0x260];
        if (compareAt >= 0) new byte[] { 0x80, 0x7B, 0x50, 0x00 }.CopyTo(code, compareAt); // cmp byte [rbx+50h], 0
        new byte[] { 0x41, 0xFF, 0x51, 0x40 }.CopyTo(code, callAt);                           // call [r9+40h]: the swap chain's Present
        return code;
    }

    [Fact]
    public void TheVerticalSyncFlagIsTheByteComparedJustBeforeThePresentCall() =>
        Assert.Equal(0x50, Frames.VsyncOffset(PresentCode(compareAt: 0x160)));

    [Fact]
    public void NoFlagWithoutTheComparison() => Assert.Equal(0, Frames.VsyncOffset(PresentCode()));

    [Fact]
    public void NoFlagWhenTheComparisonIsTooFarUp() => Assert.Equal(0, Frames.VsyncOffset(PresentCode(compareAt: 0x14F)));

    // ---- the minimum jerk ease ----

    [Theory]
    [InlineData(0u, 500_000u, 0u)]
    [InlineData(500_000u, 500_000u, 65_536u)]
    [InlineData(600_000u, 500_000u, 65_536u)]
    [InlineData(250_000u, 500_000u, 32_768u)] // half way: the curve is symmetric
    [InlineData(100u, 0u, 65_536u)]
    public void MinimumJerkEndsWhereItShould(ulong since, ulong ramp, uint expected) =>
        Assert.Equal(expected, Governor.MinJerkQ16(since, ramp));

    [Fact]
    public void MinimumJerkRisesSlowlyAtBothEnds()
    {
        var early = Governor.MinJerkQ16(50_000UL, 500_000UL);
        var middle = Governor.MinJerkQ16(250_000UL, 500_000UL);
        var late = Governor.MinJerkQ16(450_000UL, 500_000UL);
        Assert.Equal(32_768u, middle);
        Assert.InRange(early, 1u, 2_000u);
        Assert.InRange(late, 65_536u - early - 32u, 65_536u - early + 32u); // the fixed point rounds on its way
    }

    // ---- the frame times' 95th percentile ----

    [Theory]
    [InlineData(31u, 31u)]
    [InlineData(32u, 32u)]
    [InlineData(63u, 47u)]
    [InlineData(64u, 48u)]
    [InlineData(262_144u, 240u)]
    [InlineData(300_000u, 240u)]
    public void AHistogramBinPerMicrosecondThenPerSixteenth(uint us, uint bin) => Assert.Equal(bin, Governor.RenderTimes.Bin(us));

    [Theory]
    [InlineData(0u, 0u)]
    [InlineData(31u, 31u)]
    [InlineData(32u, 33u)]
    [InlineData(111u, 1008u)]
    public void ABinStandsForItsMiddle(uint bin, uint us) => Assert.Equal(us, Governor.RenderTimes.BinMidpointUs(bin));

    [Fact]
    public void The95thPercentileOfEqualFramesIsNearTheirTime()
    {
        var times = new Governor.RenderTimes();
        for (var i = 0; i < 300; i++) times.Observe(1000);
        Assert.Equal(1008u, times.EstimateUs());
    }

    [Fact]
    public void TheGovernorKeepsThePercentileAndTheSmoothedFrameTime()
    {
        var governor = new Governor();
        governor.Init(new Governor.Policy(Speed5Decouple: true, Speed5RenderMs: 16, IdleGraceMs: 200, BackgroundRenderMs: 350));
        Assert.Equal(0u, governor.RenderP95Us);
        for (uint i = 1; i <= 300; i++) governor.FrameRendered(i * 16_000, 16_000);
        Assert.Equal(16_128u, governor.RenderP95Us); // the middle of the bin 16000 µs falls in
    }

    // ---- dropping frames ----

    [Fact]
    public void AFrameIsDroppedOnlyWhileTheLastOneIsYoungerThanTheIntervalAndThePlayerIsIdle()
    {
        var governor = new Governor();
        governor.Init(new Governor.Policy(Speed5Decouple: true, Speed5RenderMs: 16, IdleGraceMs: 200, BackgroundRenderMs: 350));
        Assert.False(governor.SkipForegroundVisuals(1000, idleMs: 10_000, pendingInput: false)); // nothing drawn yet
        governor.RenderCompletedAt(1000);
        Assert.True(governor.SkipForegroundVisuals(1005, idleMs: 10_000, pendingInput: false));
        Assert.False(governor.SkipForegroundVisuals(1016, idleMs: 10_000, pendingInput: false)); // the interval is over
        Assert.False(governor.SkipForegroundVisuals(1005, idleMs: 10_000, pendingInput: true)); // input is waiting
        Assert.False(governor.SkipForegroundVisuals(1005, idleMs: 100, pendingInput: false)); // the player was active just now
    }

    [Fact]
    public void NoFrameIsDroppedWithTheDecouplingOff()
    {
        var governor = new Governor();
        governor.Init(new Governor.Policy(Speed5Decouple: false, Speed5RenderMs: 16, IdleGraceMs: 0, BackgroundRenderMs: 350));
        governor.RenderCompletedAt(1000);
        Assert.False(governor.SkipForegroundVisuals(1005, idleMs: 10_000, pendingInput: false));
    }

    // ---- speed 5, from the hourly ticks ----

    private static Frames Ticks(int count, double periodMs, double workMs)
    {
        var frames = new Frames();
        for (var i = 0; i < count; i++) frames.Tick(1000 + i * periodMs, 1000 + i * periodMs + workMs); // never from 0: the first moment is "none"
        return frames;
    }

    [Fact]
    public void ShortTickPeriodsMakeSpeed5AfterTheirAverageSettles()
    {
        Assert.False(Ticks(6, periodMs: 100, workMs: 10).Speed5Active);
        Assert.True(Ticks(7, periodMs: 100, workMs: 10).Speed5Active);
    }

    [Fact]
    public void SlowTicksAreNotSpeed5() => Assert.False(Ticks(50, periodMs: 1000, workMs: 10).Speed5Active);

    [Fact]
    public void TicksThatFillTheirFrameAreSpeed5ThreeInARow()
    {
        Assert.False(Ticks(3, periodMs: 200, workMs: 190).Speed5Active);
        Assert.True(Ticks(4, periodMs: 200, workMs: 190).Speed5Active);
    }

    [Fact]
    public void OneSlowTickEndsSpeed5()
    {
        var frames = Ticks(7, periodMs: 100, workMs: 10);
        Assert.True(frames.Speed5Active);
        frames.Tick(2700, 2710); // a full second after the last one: the average period leaves the fast range
        Assert.False(frames.Speed5Active);
    }
}
