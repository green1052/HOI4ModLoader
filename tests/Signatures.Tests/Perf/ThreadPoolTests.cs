using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The thread pool's decisions on made-up worker slots and CPU layouts: which workers a wake-up reaches, and how many
/// workers a CPU gets.
/// </summary>
public unsafe class ThreadPoolTests
{
    private const int SlotSize = 0xA0, SlotState = 0x98;
    private static byte* _slots;
    private static int _woken;
    private static readonly int[] Order = new int[16];

    [UnmanagedCallersOnly]
    private static void Note(nint slot)
    {
        if (_woken < Order.Length) Order[_woken] = (int)((slot - (nint)_slots) / SlotSize);
        _woken++;
        *(byte*)(slot + SlotState) = 2; // as the game's wake does: the slot is notified now
    }

    // Six worker slots in the given wake states (0 awake, 1 sleeping, 2 notified).
    private static byte* Slots(byte a, byte b, byte c, byte d, byte e, byte f)
    {
        var slots = (byte*)NativeMemory.AllocZeroed((nuint)(6 * SlotSize));
        var states = new[] { a, b, c, d, e, f };
        for (var i = 0; i < states.Length; i++) slots[i * SlotSize + SlotState] = states[i];
        _slots = slots;
        _woken = 0;
        return slots;
    }

    private static int[] Woken => Order.Take(_woken).ToArray();

    // ---- a wake-up of n workers: the sleeping ones first, then those not yet notified, never more than asked ----

    [Fact]
    public void AWakeUpOfThreeReachesTwoSleepersAndOneQuietOne()
    {
        var slots = Slots(0, 1, 2, 2, 1, 0);
        Assert.Equal(3, TaskThreads.WakeBounded(slots, 6, 3, &Note));
        Assert.Equal(new[] { 1, 4, 0 }, Woken);
        NativeMemory.Free(slots);
    }

    [Fact]
    public void AWakeUpReachesNobodyWhoIsAlreadyNotified()
    {
        var slots = Slots(2, 2, 2, 2, 2, 2);
        Assert.Equal(0, TaskThreads.WakeBounded(slots, 6, 5, &Note));
        Assert.Empty(Woken);
        NativeMemory.Free(slots);
    }

    [Fact]
    public void AWakeUpForMoreThanThereAreWakesEveryoneOnce()
    {
        var slots = Slots(0, 2, 1, 0, 2, 1);
        Assert.Equal(4, TaskThreads.WakeBounded(slots, 6, 99, &Note));
        Assert.Equal(new[] { 2, 5, 0, 3 }, Woken);
        NativeMemory.Free(slots);
    }

    [Fact]
    public void OneWakeUpReachesTheFirstSleeper()
    {
        var slots = Slots(0, 0, 1, 1, 1, 0);
        Assert.True(TaskThreads.WakeOne(slots, 6, &Note));
        Assert.Equal(new[] { 2 }, Woken);
        NativeMemory.Free(slots);
    }

    [Fact]
    public void OneWakeUpIsSwallowedWhenAWorkerIsAlreadyNotified()
    {
        var slots = Slots(0, 0, 2, 0, 0, 0);
        Assert.False(TaskThreads.WakeOne(slots, 6, &Note));
        Assert.Empty(Woken);
        NativeMemory.Free(slots);
    }

    [Fact]
    public void OneWakeUpReachesTheFirstAwakeWorkerWhenNobodySleeps()
    {
        var slots = Slots(0, 0, 0, 0, 0, 0);
        Assert.True(TaskThreads.WakeOne(slots, 6, &Note));
        Assert.Equal(new[] { 0 }, Woken);
        NativeMemory.Free(slots);
    }

    // ---- the cascade: a worker that took work wakes up to two sleepers, less those already notified ----

    [Fact]
    public void TheCascadeWakesNobodyWithoutQueuedWork() { var s = Slots(1, 1, 1, 1, 1, 1); Assert.Equal(0, TaskThreads.Cascade(s, 6, 0, &Note)); Assert.Empty(Woken); NativeMemory.Free(s); }

    [Fact]
    public void TheCascadeWakesOneSleeperForOneItem() { var s = Slots(0, 1, 1, 1, 1, 1); Assert.Equal(1, TaskThreads.Cascade(s, 6, 1, &Note)); Assert.Equal(new[] { 1 }, Woken); NativeMemory.Free(s); }

    [Fact]
    public void TheCascadeStaysQuietWhenANotifiedWorkerCoversTheWork() { var s = Slots(0, 1, 2, 1, 1, 1); Assert.Equal(0, TaskThreads.Cascade(s, 6, 1, &Note)); Assert.Empty(Woken); NativeMemory.Free(s); }

    [Fact]
    public void TheCascadeWakesTwoSleepersForFiveItemsLessTwoNotified()
    {
        var s = Slots(0, 1, 2, 1, 2, 1);
        Assert.Equal(2, TaskThreads.Cascade(s, 6, 5, &Note));
        Assert.Equal(new[] { 1, 3 }, Woken);
        NativeMemory.Free(s);
    }

    [Fact]
    public void TheCascadeStaysQuietWhenFourNotifiedCoverThreeItems() { var s = Slots(2, 1, 2, 2, 2, 1); Assert.Equal(0, TaskThreads.Cascade(s, 6, 3, &Note)); Assert.Empty(Woken); NativeMemory.Free(s); }

    [Fact]
    public void TheCascadeWakesOneSleeperWhenTwoNotifiedLeaveOneOfThree() { var s = Slots(2, 1, 2, 1, 1, 0); Assert.Equal(1, TaskThreads.Cascade(s, 6, 3, &Note)); Assert.Equal(new[] { 1 }, Woken); NativeMemory.Free(s); }

    // ---- how far one wake-up may reach ----

    [Theory]
    [InlineData(16, 16, 7, true, 7)]
    [InlineData(5, 16, 7, true, 5)]
    [InlineData(16, 16, 2, true, 4)]
    [InlineData(16, 16, 8, true, 8)]
    [InlineData(16, 16, 7, false, 16)]
    public void AWakeUpReachesTheFastWorkersCountAtLeastFour(int count, int slots, int fast, bool cascade, int expected) =>
        Assert.Equal(expected, TaskThreads.WakeCap(count, slots, fast, cascade));

    // ---- the worker counts ----

    private static Cpu.Layout SixCoresTwelveThreads() => new() { LogicalCpus = 12, MaxL3Kb = 18432, MinL3Kb = 18432, CacheDomains = 1, LargestCacheDomain = 12 };

    [Fact]
    public void SixAlikeCoresGetElevenWorkersAndTwoLowOnes()
    {
        var cpu = SixCoresTwelveThreads();
        Assert.Equal(11, Cpu.OptimalWorkers(cpu));
        Assert.Equal(11, Cpu.SafeNormalWorkerCap(cpu));
        Assert.Equal((11, 2), TaskThreads.Caps(0, 0, cpu));
    }

    [Theory]
    [InlineData(3, 1, 3, 2)]      // a number counts from 2
    [InlineData(100, 100, 64, 32)]
    [InlineData(-1, -1, -1, -1)]  // below 0: no cap
    [InlineData(0, -5, 11, -1)]
    public void TheWorkerCapSettings(int normal, int low, int expectedNormal, int expectedLow) =>
        Assert.Equal((expectedNormal, expectedLow), TaskThreads.Caps(normal, low, SixCoresTwelveThreads()));

    [Fact]
    public void FourCpusGetNoFewerThanFourWorkers()
    {
        var cpu = new Cpu.Layout { LogicalCpus = 4, MaxL3Kb = 8192, MinL3Kb = 8192, CacheDomains = 1, LargestCacheDomain = 4 };
        Assert.Equal(4, Cpu.SafeNormalWorkerCap(cpu));
        Assert.Equal((3, 2), TaskThreads.Caps(0, 0, cpu));
    }

    [Fact]
    public void ASteamDeckGetsFourWorkers()
    {
        var cpu = new Cpu.Layout { LogicalCpus = 8, SteamDeck = true };
        Assert.Equal(4, Cpu.SafeNormalWorkerCap(cpu));
        Assert.Equal((4, 2), TaskThreads.Caps(0, 0, cpu));
    }

    [Fact]
    public void EightFastAndEightSlowCoresLeaveTheMainThreadAFastOne()
    {
        // A hybrid CPU: 8 P cores with two threads each, 8 E cores, one last level cache.
        var cpu = new Cpu.Layout
        {
            LogicalCpus = 32, Hybrid = true, FastCpuSets = 16, SlowCpuSets = 16, FastCores = 8, SlowCores = 8,
            MaxL3Kb = 30720, MinL3Kb = 30720, CacheDomains = 1, LargestCacheDomain = 32,
        };
        Assert.True(cpu.Asymmetric);
        Assert.Equal(15, Cpu.OptimalWorkers(cpu));
        Assert.Equal(7, Cpu.SafeNormalWorkerCap(cpu)); // the fast cores less one
        Assert.Equal((15, 2), TaskThreads.Caps(0, 0, cpu));
        Assert.True(Cpu.SpinHoldDisabled(cpu));
    }

    [Fact]
    public void ThisCpuIsDetected()
    {
        var cpu = Cpu.Info;
        Assert.InRange(cpu.LogicalCpus, 1, 256);
        Assert.True(cpu.CacheDomains >= 1 && cpu.MinL3Kb >= 0);
        Assert.InRange(Cpu.SafeNormalWorkerCap(cpu), 2, 16);
        Assert.InRange(Cpu.OptimalWorkers(cpu), 1, 64);
    }

    // ---- a struct field's offset as the game's code reads it ----

    [Fact]
    public void TheInstructionStubsAreMadeAndTheClockRuns()
    {
        // Three instructions written to executable memory: without them the timed waits are off.
        Assert.True(Instructions.HasClock);
        var before = Instructions.Now();
        Thread.Sleep(2);
        Assert.True(Instructions.Now() > before);
        if (Cpu.Info.Waitpkg) Assert.True(Instructions.HasWait); // the CPU has the wait instructions: so do we
    }

    [Fact]
    public void AFieldOffsetIsReadFromTheInstructionThatUsesIt()
    {
        Span<byte> code = [0x40, 0x53, 0x48, 0x8B, 0x59, 0x18, 0x0F, 0xB6, 0x43, 0x60, 0x3C, 0x02];
        fixed (byte* at = code)
        {
            Assert.Equal(0x18, TaskThreads.FieldAfter((nint)at, [0x48, 0x8B, 0x59], code.Length));
            Assert.Equal(0x60, TaskThreads.FieldAfter((nint)at, [0x0F, 0xB6, 0x43], code.Length));
            Assert.Equal(0, TaskThreads.FieldAfter((nint)at, [0x8B, 0x4B], code.Length));
        }
    }
}
