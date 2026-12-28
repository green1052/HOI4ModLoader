using System.Text;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The two buffers on paper: the size a PhysFS read buffer is clamped to, the mutex helpers the logger's flush
/// shows in the installed exe, the vtable of the PhysFS virtual file, and how a flush is skipped.
/// </summary>
public unsafe class ReadBufferTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [Theory]
    [InlineData(1UL << 20, 100L, 4096UL)]        // a small file: one page
    [InlineData(1UL << 20, 5000L, 8192UL)]       // rounded up to 4 KB
    [InlineData(1UL << 20, 4096L, 4096UL)]
    [InlineData(1UL << 20, 2UL << 20, 1UL << 20)] // a larger file: what was asked
    [InlineData(65536UL, 100L, 65536UL)]         // 64 KB or less is not looked at
    [InlineData(65537UL, 100L, 4096UL)]
    [InlineData(65537UL, 0L, 65537UL)]           // nothing known of the file
    [InlineData(65537UL, -5L, 65537UL)]
    public void AReadBufferIsNoLargerThanTheFile(ulong asked, long length, ulong expected) => Assert.Equal(expected, AdaptiveBuffer.Clamped(asked, length));

    [Fact]
    public void TheLoggerFlushShowsItsMutex()
    {
        var flush = Game.Value.FindAll(Performance.Signatures.FileLoggerFlush)[0];
        // `test byte ptr [rcx+50h],1; jne` at +0x12; the getter `lea rax,[mutex]; ret` is the first call, the lock the second, the unlock the last.
        Assert.Equal(0x12, new ReadOnlySpan<byte>((void*)flush, 0x40 - 10).IndexOf(new byte[] { 0xF6, 0x41, 0x50, 0x01 }.AsSpan()));
        Assert.True(BufferedLogger.MutexHelpers(Game.Value, (byte*)flush, out var get, out var take, out var release));
        Assert.Equal(flush - 0x22935D0 + 0x2556370, get);
        Assert.Equal(flush - 0x22935D0 + 0x2560E80, take);
        Assert.Equal(flush - 0x22935D0 + 0x25610B0, release);
        Assert.Equal(new byte[] { 0x48, 0x8D, 0x05 }, new ReadOnlySpan<byte>((void*)get, 3).ToArray());
        Assert.Equal((byte)0xC3, *(byte*)(get + 7));
    }

    [Fact]
    public void NothingIsTakenFromAFlushThatIsNotShapedLikeThat()
    {
        byte[] zeros = new byte[0x180];
        fixed (byte* at = zeros)
        {
            Assert.False(BufferedLogger.MutexHelpers(Game.Value, at, out _, out _, out _)); // no test of the flag
            zeros[0x12] = 0xF6; zeros[0x13] = 0x41; zeros[0x14] = 0x50; zeros[0x15] = 0x01;
            Assert.False(BufferedLogger.MutexHelpers(Game.Value, at, out _, out _, out _)); // no jump after it
            zeros[0x16] = 0x0F; zeros[0x17] = 0x85;
            MemoryMarshal.Write(zeros.AsSpan(0x18), 0x115 - 0x1C); // jne to +0x115
            Assert.False(BufferedLogger.MutexHelpers(Game.Value, at, out _, out _, out _)); // no call between: no mutex
            zeros[0x1C] = 0xE8;
            MemoryMarshal.Write(zeros.AsSpan(0x1D), 1); // a call out of the code
            Assert.False(BufferedLogger.MutexHelpers(Game.Value, at, out _, out _, out _)); // the jump target must be code
        }
    }

    [Fact]
    public void ThePhysfsVirtualFileIsKnownByItsFlush()
    {
        var image = Game.Value; // the exe mapped as data: its pointers are as it was linked
        var nt = image.Base + *(int*)(image.Base + 0x3C);
        var preferred = *(long*)(nt + 24 + 24);
        var flush = image.FindAll(Performance.Signatures.PhysfsVirtualFileFlush)[0];
        var vtable = BufferedLogger.VtableHolding(image.Base, (nint)(preferred + flush - image.Base), 3);
        Assert.Equal(flush - 0x2569BB0 + 0x2C14018, vtable);
        Assert.Equal(preferred + flush - image.Base, *(long*)(vtable + 0x18)); // slot 3: the flush
        Assert.Equal(preferred + 0x2568E90, *(long*)vtable);                   // slot 0: the destructor
        // Slot -1 is the complete object locator of SVirtualFile_PHYSFS: its type descriptor's name.
        var locator = image.Base + (*(long*)(vtable - 8) - preferred);
        Assert.Equal(1, *(int*)locator);
        Assert.Equal(".?AUSVirtualFile_PHYSFS@@", Encoding.ASCII.GetString((byte*)(image.Base + *(int*)(locator + 12) + 16), 25));
    }

    [Fact]
    public void NoVtableHoldsAnAddressThatIsNotInAnyTable() => Assert.Equal(0, BufferedLogger.VtableHolding(Game.Value.Base, 0x1234, 0));

    [Fact]
    public void AFlushWithinTheIntervalIsSkippedAndANewFileIsBuffered()
    {
        var slots = new BufferedLogger.Slot[32];
        const long interval = 300; // ticks: the interval as counted
        Assert.Equal((true, false), BufferedLogger.Decide(slots, 0x1000, 0x2000, 1000, interval)); // first seen: the buffer, and flushed
        Assert.Equal((false, true), BufferedLogger.Decide(slots, 0x1000, 0x2000, 1100, interval)); // 100 later: skipped
        Assert.Equal((false, true), BufferedLogger.Decide(slots, 0x1000, 0x2000, 1299, interval)); // just inside
        Assert.Equal((false, false), BufferedLogger.Decide(slots, 0x1000, 0x2000, 1300, interval)); // the interval over: flushed, noted
        Assert.Equal((false, true), BufferedLogger.Decide(slots, 0x1000, 0x2000, 1400, interval)); // 100 after that
        Assert.Equal((true, false), BufferedLogger.Decide(slots, 0x1000, 0x2001, 1500, interval)); // another file: the buffer again
        Assert.Equal((true, false), BufferedLogger.Decide(slots, 0x1001, 0x2000, 1600, interval)); // another logger
        Assert.Equal((true, false), BufferedLogger.Decide(slots, 0x1000, 0x2000, 1600, 0)); // back to the first file: the buffer again
        Assert.Equal((false, false), BufferedLogger.Decide(slots, 0x1000, 0x2000, 1600, 0)); // no interval: nothing skipped
        Assert.Equal((false, false), BufferedLogger.Decide(slots, 0x1000, 0x2000, 999, 0)); // the clock went back: flushed

        // 32 places: the 33rd logger takes the place of the one flushed longest ago.
        for (var i = 0L; i < 30; i++) Assert.Equal((true, false), BufferedLogger.Decide(slots, (nint)(0x3000 + i), 0x4000, 2000 + i, interval));
        Assert.Equal((true, false), BufferedLogger.Decide(slots, 0x5000, 0x6000, 3000, interval));
        Assert.Equal((true, false), BufferedLogger.Decide(slots, 0x1000, 0x2000, 3000, interval)); // gone from its place: seen anew, the buffer again
    }
}
