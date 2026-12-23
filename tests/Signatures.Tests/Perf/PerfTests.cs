using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using CallingConventions = Reloaded.Hooks.Definitions.X64.CallingConventions;

namespace Signatures.Tests;

public unsafe partial class PerfTests
{
    private static readonly string GameDir = typeof(PerfTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "HOI4Dir").Value!;

    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(GameDir, "hoi4.exe")));

    /// <summary>
    /// The struct offsets, decoded from the installed exe's code as the loader does at startup: the known 1.20.2.1 layout,
    /// and the rest non-zero. A game update that moves one fails here with the new value.
    /// </summary>
    [Fact]
    public void OffsetsOfInstalledGame()
    {
        nint At(string pattern) => Game.Value.FindAll(pattern)[0];
        var state = new PerfState
        {
            worker_entry = At(Perf.WorkerEntrySig),
            worker_sleep = At(Perf.WorkerSleepSig),
            speed_timer = At(Perf.SpeedTimerSig),
            tick_execute = At(Perf.TickExecuteSig),
            idler_idle = At(Perf.IdlerIdleSig),
            daily_update = At(Perf.DailyUpdateSig),
            navy_daily = At(Perf.NavyDailySig),
            modifier_get_value = At(Perf.ModifierGetValueSig),
        };

        PerfOffsets.Resolve(ref state);

        Assert.Equal(0x104, state.gamestate_num_players_offset);
        Assert.Equal(0x4BC, state.gamestate_speed_offset);
        Assert.Equal((0x6C1, 0x6C4), (state.idler_paused_offset, state.idler_modal_offset));
        Assert.Equal((0x38, 0x3C), (state.worker_index_offset, state.worker_priority_offset));
        Assert.Equal(0x98, state.wake_state_offset);
        Assert.Equal(0x698, state.gamestate_navy_offset);
        Assert.NotEqual(0, state.modifier_defs_ptr_addr);
        Assert.InRange(state.modifier_stride, 0x40, 0x200);
        Assert.InRange(state.modifier_dlc_mask_offset, 1, state.modifier_stride - 1);
        Assert.InRange(state.modifier_flags_offset, 1, state.modifier_stride - 1);
    }

    /// <summary>PerfFeature's bits, which the log line "perf: 0x..." shows: thirteen in a row, nothing else.</summary>
    [Fact]
    public void FeatureBitsArePerfHs()
    {
        var all = Enum.GetValues<PerfFeature>().Aggregate((a, b) => a | b);
        Assert.Equal((PerfFeature)0x1FFF, all);
        Assert.Equal((PerfFeature)(1 << 7), PerfFeature.Pacing);
        Assert.Equal((PerfFeature)(1 << 12), PerfFeature.Simd);
    }

    /// <summary>
    /// With perf not installed, as in these tests (no version.dll is loaded), the multiplayer switch is a no-op and throws nothing.
    /// </summary>
    [Fact]
    public void MultiplayerSwitchDoesNothingWhilePerfIsOff()
    {
        var thrown = Record.Exception(() =>
        {
            Perf.SetMultiplayer(true);
            Perf.SetMultiplayer(false);
        });
        Assert.Null(thrown);
    }

    /// <summary>
    /// The CPU layout as Windows tells this machine, checked against the older GetLogicalProcessorInformation, whose
    /// records are laid out another way: the same cores, the same last-level caches. No cpu sits in two cores, every
    /// cache side lies inside them, and the main thread's cpu is never a worker's.
    /// </summary>
    [Fact]
    public void CpuLayoutAsWindowsTellsIt()
    {
        var (cores, clusters, efficiency) = Perf.Threads.Layout();

        // SYSTEM_LOGICAL_PROCESSOR_INFORMATION on x64: 32 bytes each, the mask at 0, the relationship at 8, a cache's level at 16.
        var size = 0u;
        _ = GetLogicalProcessorInformation(0, ref size);
        var buffer = new byte[size];
        var expectedCores = new List<ulong>();
        var expectedCaches = new List<ulong>();
        fixed (byte* info = buffer)
        {
            _ = GetLogicalProcessorInformation((nint)info, ref size);
            for (var at = info; at < info + size; at += 32)
            {
                if (at[8] == 0) expectedCores.Add(*(ulong*)at); // RelationProcessorCore
                else if (at[8] == 2 && at[16] == 3) expectedCaches.Add(*(ulong*)at); // RelationCache, level 3
            }
        }
        Assert.Equal(expectedCores.Order(), cores.Order());
        Assert.Equal(expectedCaches.Order(), clusters.Order());

        ulong all = 0;
        foreach (var core in cores) all |= core;
        Assert.InRange(BitOperations.PopCount(all), Environment.ProcessorCount, 64); // a process may be given fewer than there are
        Assert.All(clusters, cluster => Assert.Equal(0UL, cluster & ~all));

        var (main, workers, _) = Perf.Threads.ChooseCpus(cores, clusters, efficiency, false);
        Assert.InRange(main, 0, 63);
        if (cores.Length > 1) Assert.DoesNotContain((byte)main, workers);
        Assert.InRange(workers.Length, 1, 63);
    }

    /// <summary>Four cores of two threads each, all alike, one last-level cache: the main thread on cpu 0, the others in order.</summary>
    [Fact]
    public void WorkersGetTheirOwnCores()
    {
        ulong[] cores = [0b0011, 0b1100, 0b110000, 0b11000000]; // cpus 0-1, 2-3, 4-5, 6-7
        ulong[] cache = [0b11111111];
        uint[] alike = [1, 1, 1, 1, 1, 1, 1, 1];

        var (main, workers, hybrid) = Perf.Threads.ChooseCpus(cores, cache, alike, false);
        Assert.False(hybrid);
        Assert.Equal(0, main);
        Assert.Equal(new byte[] { 2, 4, 6 }, workers);

        // With SMT: the other thread of each worker's core, the main core's own thread last.
        Assert.Equal(new byte[] { 2, 4, 6, 3, 5, 7, 1 }, Perf.Threads.ChooseCpus(cores, cache, alike, true).Workers);
    }

    /// <summary>
    /// A hybrid CPU: two fast cores with SMT on one last-level cache (cpus 0-3), four slower ones on another (cpus 4-7).
    /// The fast side is the main thread's; too few workers there, so the slower cores follow.
    /// </summary>
    [Fact]
    public void HybridCpusTakeTheFastCoresFirst()
    {
        ulong[] cores = [0b0011, 0b1100, 1UL << 4, 1UL << 5, 1UL << 6, 1UL << 7];
        ulong[] caches = [0b1111, 0b1111_0000];
        uint[] classes = [3, 3, 3, 3, 1, 1, 1, 1];

        var (main, workers, hybrid) = Perf.Threads.ChooseCpus(cores, caches, classes, false);
        Assert.True(hybrid);
        Assert.Equal(0, main);
        Assert.Equal(new byte[] { 2, 4, 5, 6, 7 }, workers);
        Assert.Equal(new byte[] { 2, 3, 1, 4, 5, 6, 7 }, Perf.Threads.ChooseCpus(cores, caches, classes, true).Workers);
    }

    /// <summary>One fast core on each cache side: the bigger side takes the main thread, the other side's fast core comes next.</summary>
    [Fact]
    public void TheBiggerCacheSideWinsATie()
    {
        ulong[] cores = [1, 1UL << 2, 1UL << 4, 1UL << 5, 1UL << 6, 1UL << 7]; // cpus 2-7 are the bigger side
        ulong[] caches = [1UL, 0b1111_1110];
        uint[] classes = [2, 0, 2, 1, 1, 1, 1, 1];

        var (main, workers, hybrid) = Perf.Threads.ChooseCpus(cores, caches, classes, false);
        Assert.True(hybrid);
        Assert.Equal(2, main);
        Assert.Equal(new byte[] { 0, 4, 5, 6, 7 }, workers);
    }

    /// <summary>A one-core machine shares its cpu; the worker count is the setting's, else one per worker cpu from 3 to 16.</summary>
    [Fact]
    public void WorkerCountAndASingleCore()
    {
        var (main, workers, _) = Perf.Threads.ChooseCpus([0b11], [0b11], [1, 1], false);
        Assert.Equal(0, main);
        Assert.Equal(new byte[] { 0 }, workers);
        Assert.Equal(new byte[] { 1 }, Perf.Threads.ChooseCpus([0b11], [0b11], [1, 1], true).Workers);

        Assert.Equal(3, Perf.Threads.Recommended(0, 1));
        Assert.Equal(3, Perf.Threads.Recommended(0, 3));
        Assert.Equal(16, Perf.Threads.Recommended(0, 40));
        Assert.Equal(3, Perf.Threads.Recommended(-5, 3));
        Assert.Equal(1, Perf.Threads.Recommended(1, 3));
        Assert.Equal(63, Perf.Threads.Recommended(100, 3));
    }

    /// <summary>
    /// Threads' PforCtor hook: tiny loops run inline, fixed chunks are cut to four a worker, one-item tasks grow
    /// to sixteen chunks a worker (2 to 32 items), and only what a setting asks for changes.
    /// </summary>
    [Fact]
    public void ParallelLoopsAreCutToFitTheWorkers()
    {
        (int Job, int Chunk) Cut(int count, int job, int threads, int chunk, bool dynamic = true, bool smart = true)
        {
            Perf.Threads.Chunk(ref job, ref chunk, 0, count, threads, dynamic, smart);
            return (job, chunk);
        }

        Assert.Equal((3, -1), Cut(2, 0, 8, 64)); // a tiny loop runs inline...
        Assert.Equal((3, -1), Cut(1, 2, 8, 1)); // ...whatever its job type
        Assert.Equal((0, 64), Cut(0, 0, 8, 64)); // nothing to loop over: as it was
        Assert.Equal((1, 64), Cut(2, 1, 8, 64, smart: false));
        Assert.Equal((0, 3), Cut(100, 0, 8, 64)); // four chunks a worker: 100 / 32
        Assert.Equal((0, 1), Cut(100, 0, 8, 1)); // only ever shrunk
        Assert.Equal((0, 64), Cut(7, 0, 8, 64)); // too few items to bother
        Assert.Equal((0, 64), Cut(100, 0, 8, 64, dynamic: false));
        Assert.Equal((2, 32), Cut(8192, 2, 8, 1)); // sixteen chunks a worker, 2 to 32 items
        Assert.Equal((2, 32), Cut(1_000_000, 2, 1, 1));
        Assert.Equal((2, 2), Cut(4096, 2, 100, 1));
        Assert.Equal((2, 64), Cut(8192, 2, 8, 64)); // only ever grown
        Assert.Equal((2, 1), Cut(4095, 2, 8, 1));
    }

    /// <summary>
    /// Pacing's NextTickFits: another game hour goes into a frame only in single player, at speed 5, running,
    /// with no input waiting and an hour having passed, and inside the budget.
    /// </summary>
    [Fact]
    public void Speed5AddsHoursOnlyWhileTheyFitTheFrame()
    {
        var state = new PerfState { MaxTicksPerFrame = 6, StopOnDaily = true, FrameBudgetMs = 42 };
        var frame = new Perf.Pacing.Frame(1, 4, false, false, false, true, false);
        bool Fits(Perf.Pacing.Frame of, int ticks = 1, double elapsed = 1, double estimate = 1) =>
            Perf.Pacing.NextTickFits(ref state, in of, ticks, elapsed, estimate);

        Assert.True(Fits(frame));
        Assert.False(Fits(frame, ticks: 6)); // the tick limit
        Assert.False(Fits(frame with { TickAdvanced = false })); // the last hour did not advance the game
        Assert.False(Fits(frame with { Players = 2 })); // multiplayer
        Assert.False(Fits(frame with { Speed = 3 })); // a slower speed
        Assert.False(Fits(frame with { Paused = true }));
        Assert.False(Fits(frame with { ModalBlocked = true }));
        Assert.False(Fits(frame with { InputPending = true }));
        Assert.False(Fits(frame with { Daily = true })); // the day boundary
        Assert.False(Fits(frame, elapsed: 42)); // the budget is spent
        Assert.True(Fits(frame, elapsed: 41, estimate: 0.25)); // under half a millisecond counts as half
        Assert.False(Fits(frame, elapsed: 41.75, estimate: 0.25));
        state.StopOnDaily = false;
        Assert.True(Fits(frame with { Daily = true }));
        Assert.True(Perf.Pacing.SelfTest());
    }

    /// <summary>Pacing's AlertsCanWait: only in the frame state speed 5 batches in, and while the last run is younger than the interval.</summary>
    [Fact]
    public void AlertsWaitInsideTheInterval()
    {
        var frame = new Perf.Pacing.Frame(1, 4, false, false, false, false, false);
        bool Waits(Perf.Pacing.Frame of, long last, long interval) => Perf.Pacing.AlertsCanWait(in of, 1000, last, interval);

        Assert.True(Waits(frame, 900, 200));
        Assert.False(Waits(frame, 800, 200)); // the interval is over
        Assert.False(Waits(frame, 0, 200)); // never ran yet
        Assert.False(Waits(frame, 900, 0)); // no throttling asked for
        Assert.False(Waits(frame with { Players = 2 }, 900, 200));
        Assert.False(Waits(frame with { Speed = 3 }, 900, 200));
        Assert.False(Waits(frame with { Paused = true }, 900, 200));
        Assert.False(Waits(frame with { ModalBlocked = true }, 900, 200));
        Assert.False(Waits(frame with { InputPending = true }, 900, 200));
    }

    /// <summary>How long an hourly tick takes (Pacing's Blend): the first length, then an eighth of the newest each time.</summary>
    [Fact]
    public void TheHourlyLengthIsBlended()
    {
        Assert.Equal(100UL, Perf.Pacing.Blend(0, 100));
        Assert.Equal(100UL, Perf.Pacing.Blend(100, 100)); // a steady length stays
        Assert.Equal(125UL, Perf.Pacing.Blend(100, 300)); // (700 + 300) / 8
        Assert.Equal(171UL, Perf.Pacing.Blend(125, 500)); // (875 + 500) / 8, cut
    }

    /// <summary>
    /// Pacing's TrySample: the players and speed from the game state, paused and modal from the idler,
    /// each as the last frame saw them; and unknown (so: one player, paused) without the objects, or two seconds after
    /// the last frame.
    /// </summary>
    [Fact]
    public void TheFrameIsReadFromTheGameState()
    {
        var gamestate = stackalloc byte[0x40];
        var idler = stackalloc byte[8];
        try
        {
            const long seen = 1_000_000_000L, frequency = 10_000_000;
            Perf.State = new PerfState
            {
                QpcFrequency = frequency, gamestate_speed_offset = 0x10, gamestate_num_players_offset = 0x20, idler_paused_offset = 1, idler_modal_offset = 2,
                Gamestate = (nint)gamestate, Idler = (nint)idler, GamestateSeen = seen, IdlerSeen = seen,
            };
            *(int*)(gamestate + 0x20) = 1;
            *(int*)(gamestate + 0x10) = 4;

            Assert.True(Perf.Pacing.TrySample(seen + 5, out var frame));
            Assert.Equal(new Perf.Pacing.Frame(1, 4, false, false, false, false, false), frame);

            *(int*)(gamestate + 0x20) = 3; // the observers of a multiplayer game
            *(int*)(gamestate + 0x10) = 3;
            idler[1] = 1;
            Assert.True(Perf.Pacing.TrySample(seen + 5, out frame));
            Assert.Equal(new Perf.Pacing.Frame(3, 3, true, false, false, false, false), frame);

            var unknown = new Perf.Pacing.Frame(1, 0, true, false, false, false, false);
            Assert.False(Perf.Pacing.TrySample(seen + frequency * 2 + 1, out frame)); // two seconds without a frame
            Assert.Equal(unknown, frame);
            Perf.State.Idler = 0; // no idler yet
            Assert.False(Perf.Pacing.TrySample(seen + 5, out frame));
            Assert.Equal(unknown, frame);
            Perf.State.Idler = (nint)idler;
            Perf.State.idler_modal_offset = 0; // a game update hid an offset
            Assert.False(Perf.Pacing.TrySample(seen + 5, out frame));
            Assert.Equal(unknown, frame);
        }
        finally { Perf.State = default; }
    }

    // ---- the hook mechanics, on two small x64 functions in memory of the test's own ----

    [Function(CallingConventions.Microsoft)]
    private delegate int SixArgsFn(int a, int b, int c, int d, int e, int f);

    [Function(CallingConventions.Microsoft)]
    private delegate float FloatFn(float a, float b);

    private static delegate* unmanaged<int, int, int, int, int, int, int> _six;

    [UnmanagedCallersOnly]
    private static int AddHundred(int a, int b, int c, int d, int e, int f) => _six(a, b, c, d, e, f) + 100;

    /// <summary>
    /// What perf's hooks stand on, without the game: a raw function-pointer hook (Patches.HookPointer) onto a static
    /// UnmanagedCallersOnly detour, six arguments wide like the parallel-for constructor (two of them on the stack), and a
    /// delegate hook (Patches.Hook) on a function taking floats, like the speed timer. Each calls the original through its
    /// trampoline, and a revert puts the function's own bytes back.
    /// </summary>
    [Fact]
    public void HooksCallTheOriginalAndRevertCleanly()
    {
        // int add(int a, int b, int c, int d, int e, int f): the four register arguments and the two stack ones, summed.
        byte[] add = [0x8B, 0xC1, 0x03, 0xC2, 0x41, 0x03, 0xC0, 0x41, 0x03, 0xC1, 0x44, 0x8B, 0x54, 0x24, 0x28, 0x41, 0x03, 0xC2,
            0x44, 0x8B, 0x54, 0x24, 0x30, 0x41, 0x03, 0xC2, 0xC3];
        // float addf(float a, float b) { return a + b; }: addss, then no-ops a hook's jump may overwrite, then ret.
        byte[] addf = [0xF3, 0x0F, 0x58, 0xC1, 0x89, 0xC0, 0x89, 0xC0, 0x89, 0xC0, 0x89, 0xC0, 0x89, 0xC0, 0x89, 0xC0, 0x89, 0xC0, 0x89, 0xC0, 0xC3];
        const uint commitAndReserve = 0x3000, executeReadWrite = 0x40, release = 0x8000;
        var page = VirtualAlloc(0, 4096, commitAndReserve, executeReadWrite);
        Assert.NotEqual(0, page);
        Patches.Owner = "Signatures.Tests";
        try
        {
            Marshal.Copy(add, 0, page, add.Length);
            Marshal.Copy(addf, 0, page + 256, addf.Length);
            var six = (delegate* unmanaged<int, int, int, int, int, int, int>)page;
            var floats = (delegate* unmanaged<float, float, float>)(page + 256);
            Assert.Equal(21, six(1, 2, 3, 4, 5, 6));
            Assert.Equal(1.5f, floats(0.25f, 1.25f));

            var pointer = Patches.HookPointer<SixArgsFn>(page, (delegate* unmanaged<int, int, int, int, int, int, int>)&AddHundred);
            _six = (delegate* unmanaged<int, int, int, int, int, int, int>)pointer.OriginalFunctionAddress;
            IHook<FloatFn>? hook = null;
            hook = Patches.Hook<FloatFn>(page + 256, (a, b) => hook!.OriginalFunction(a, b) + 1f);
            Assert.Equal(121, six(1, 2, 3, 4, 5, 6));
            Assert.Equal(2.5f, floats(0.25f, 1.25f));

            Patches.Revert("Signatures.Tests");
            Assert.Equal(21, six(1, 2, 3, 4, 5, 6));
            Assert.Equal(1.5f, floats(0.25f, 1.25f));
        }
        finally
        {
            Patches.Revert("Signatures.Tests"); // a failed assert above: the hooks still go
            Patches.Owner = null;
            _ = VirtualFree(page, 0, release);
        }
    }

    /// <summary>A patch belongs to whoever loads: with nobody loading, HookPointer refuses, like Hook does.</summary>
    [Fact]
    public void AHookNeedsAnOwner()
    {
        Assert.Throws<InvalidOperationException>(() => Patches.HookPointer<SixArgsFn>(1, (delegate* unmanaged<int, int, int, int, int, int, int>)&AddHundred));
    }

    /// <summary>
    /// The daily update's air and navy halves (Pacing's daily DAG), end to end on stand-ins: a hooked "daily update"
    /// that calls a hooked "air" and then a hooked "navy", each counting its runs. In single player the helper thread runs
    /// the navy beside the air, and the navy hook that follows does nothing; in multiplayer one runs after the other, as
    /// vanilla. The hourly and daily hooks count the ticks.
    /// </summary>
    [Fact]
    public void TheNavysDailyUpdateRunsBesideTheAirs()
    {
        var page = VirtualAlloc(0, 4096, 0x3000, 0x40);
        Assert.NotEqual(0, page);
        nint air = page, navy = page + 64, daily = page + 128, hourly = page + 192, manager = page + 512, airRuns = page + 3000, navyRuns = page + 3004;
        var gamestate = stackalloc nint[2];
        gamestate[1] = manager; // where gamestate_navy_offset says the navy manager is
        Patches.Owner = "Signatures.Tests";
        try
        {
            var airCode = Counting(airRuns);
            var navyCode = Counting(navyRuns);
            Marshal.Copy(airCode, 0, air, airCode.Length);
            Marshal.Copy(navyCode, 0, navy, navyCode.Length);
            var code = new List<byte>();
            code.AddRange([0x48, 0x83, 0xEC, 0x28]); // sub rsp, 28h: a frame of a compiled function, with shadow space and the stack aligned
            Call(code, daily, air);
            code.AddRange([0x48, 0xB9]); // mov rcx, manager: what the navy's daily update is called with
            code.AddRange(BitConverter.GetBytes((ulong)manager));
            Call(code, daily, navy);
            code.AddRange([0x48, 0x83, 0xC4, 0x28, 0xC3]); // add rsp, 28h; ret
            Marshal.Copy([.. code], 0, daily, code.Count);
            var hourlyCode = Padding();
            Marshal.Copy(hourlyCode, 0, hourly, hourlyCode.Length); // an hour only has to return

            var state = (nint)gamestate;
            var run = (delegate* unmanaged<nint, void>)daily;
            run(state); // unhooked, the stand-ins call air, then navy
            Assert.Equal((1, 1), (*(int*)airRuns, *(int*)navyRuns));
            *(int*)airRuns = *(int*)navyRuns = 0;

            Perf.State = new PerfState
            {
                QpcFrequency = 10_000_000, DailyConcurrency = true, gamestate_navy_offset = 8,
                daily_update = daily, hourly_update = hourly, air_daily = air, navy_daily = navy,
            };
            Assert.Equal(PerfFeature.Dag, Perf.Pacing.Install(ref Perf.State));

            run(state); // a day in single player: the navy beside the air, and the navy hook that follows does nothing
            Assert.Equal(1, *(int*)airRuns);
            Assert.Equal(1, *(int*)navyRuns);
            Assert.Equal(1u, Perf.State.DailySeq);

            Perf.SetMultiplayer(true); // lockstep: one after the other, as vanilla
            run(state);
            Assert.Equal(2, *(int*)airRuns);
            Assert.Equal(2, *(int*)navyRuns);

            Perf.SetMultiplayer(false);
            run(state);
            Assert.Equal(3, *(int*)airRuns);
            Assert.Equal(3, *(int*)navyRuns);
            Assert.Equal(3u, Perf.State.DailySeq);

            ((delegate* unmanaged<nint, void>)hourly)(state); // an hour: counted, timed, and told to the spin wait
            Assert.Equal(1u, Perf.State.HourlySeq);
            Assert.True(Perf.State.HourlyEma > 0);
            Assert.True(Volatile.Read(ref Perf.State.LastTickQpc) > 0);
        }
        finally
        {
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLogicalProcessorInformation(nint buffer, ref uint returnedLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint VirtualAlloc(nint address, nint size, uint allocationType, uint protect);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualFree(nint address, nint size, uint freeType);
}
