using System.Numerics;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using CallingConventions = Reloaded.Hooks.Definitions.X64.CallingConventions;

namespace Signatures.Tests;

public unsafe partial class PerfTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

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

    /// <summary>PerfFeature's bits in Perf\Perf.cs, which the log line "perf: 0x..." shows: thirteen in a row, nothing else.</summary>
    [Fact]
    public void FeatureBitsArePerfCs()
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

    /// <summary>
    /// Threads' raw hooks end to end on stand-ins: the core count the game asks for is one above the worker count, from
    /// 4 to 64; a parallel loop's constructor cuts its descriptor as Chunk decides, once the settings say so, and touches
    /// nothing else; a wake doubles only 1 to 32 workers; a worker's wait calls the game's own once, after a brief spin
    /// while the simulation runs; and the worker entry, pinned by version.dll's native detour when it is built.
    /// </summary>
    [Fact]
    public void ThreadsHooksAnswerAsTheSettingsSay()
    {
        var page = ExecutablePage();
        nint coreCount = page, entry = page + 64, pfor = page + 128, wake = page + 256, sleep = page + 320;
        nint entrySeen = page + 3000, entryRuns = page + 3008, pforSeen = page + 3016, pforRuns = page + 3048, chunkCell = page + 3052,
            wakeSeen = page + 3056, wakeRuns = page + 3068, sleepSeen = page + 3072, sleepRuns = page + 3080;
        var (cores, clusters, efficiency) = Perf.Threads.Layout();
        var workers = Perf.Threads.ChooseCpus(cores, clusters, efficiency, false).Workers;
        _ = GetProcessAffinityMask(-1, out var processMask, out _); // -1: GetCurrentProcess()
        Patches.Owner = "Signatures.Tests";
        try
        {
            Put(coreCount, Padding());
            Put(entry, Noting(entrySeen, entryRuns));
            Put(wake, Noting(wakeSeen, wakeRuns, count: true));
            Put(sleep, Noting(sleepSeen, sleepRuns));

            // The game's constructor: notes its arguments, then writes the descriptor it is handed (self): three markers,
            // begin, end, the most threads, the chunk size a cell of the test's says, the job type and the task system; returns it
            var code = new List<byte>();
            code.AddRange([0x49, 0xBA]);
            code.AddRange(Imm64((ulong)pforSeen)); // mov r10, seen
            Bytes(code, 0x49, 0x89, 0x0A); // mov [r10], rcx: self
            Bytes(code, 0x41, 0x89, 0x52, 0x08); // mov [r10+8], edx: begin
            Bytes(code, 0x45, 0x89, 0x42, 0x0C); // mov [r10+0Ch], r8d: end
            Bytes(code, 0x45, 0x89, 0x4A, 0x10); // mov [r10+10h], r9d: job type
            Bytes(code, 0x8B, 0x44, 0x24, 0x28); // mov eax, [rsp+28h]: max threads, the fifth argument
            Bytes(code, 0x41, 0x89, 0x42, 0x14); // mov [r10+14h], eax
            Bytes(code, 0x4C, 0x8B, 0x5C, 0x24, 0x30); // mov r11, [rsp+30h]: task system, the sixth
            Bytes(code, 0x4D, 0x89, 0x5A, 0x18); // mov [r10+18h], r11
            Bytes(code, 0x89, 0x51, 0x0C); // mov [rcx+0Ch], edx: begin
            Bytes(code, 0x44, 0x89, 0x41, 0x10); // mov [rcx+10h], r8d: end
            Bytes(code, 0x89, 0x41, 0x14); // mov [rcx+14h], eax: max threads
            code.AddRange([0x49, 0xBA]);
            code.AddRange(Imm64((ulong)chunkCell)); // mov r10, the chunk size cell
            Bytes(code, 0x41, 0x8B, 0x02, 0x89, 0x41, 0x18); // mov eax, [r10]; mov [rcx+18h], eax: the chunk size
            Bytes(code, 0x44, 0x89, 0x49, 0x1C); // mov [rcx+1Ch], r9d: job type
            Bytes(code, 0x4C, 0x89, 0x59, 0x20); // mov [rcx+20h], r11: task system
            Bytes(code, 0xC7, 0x01, 0x11, 0x11, 0x11, 0x11); // three markers...
            Bytes(code, 0xC7, 0x41, 0x04, 0x22, 0x22, 0x22, 0x22);
            Bytes(code, 0xC7, 0x41, 0x08, 0x33, 0x33, 0x33, 0x33);
            code.AddRange([0x48, 0xB8]);
            code.AddRange(Imm64((ulong)pforRuns));
            code.AddRange([0xFF, 0x00, 0x48, 0x89, 0xC8, 0xC3]); // inc dword ptr [rax]; mov rax, rcx; ret
            Put(pfor, [.. code]);

            // The core count: the worker setting's, one above (the main thread's), from 4 to 64; per worker cpu when the setting says nothing
            var core = (delegate* unmanaged<uint>)coreCount;
            foreach (var (threads, expected) in new[] { (1, 4u), (30, 31u), (63, 64u), (100, 64u) })
            {
                Perf.State = new PerfState { WorkerThreads = threads, get_core_count = coreCount };
                Assert.Equal(PerfFeature.Threads, Perf.Threads.Install(ref Perf.State));
                Assert.Equal(expected, core());
                Patches.Revert("Signatures.Tests");
            }
            Perf.State = new PerfState { ThreadAffinity = true, get_core_count = coreCount, worker_entry = entry };
            Assert.Equal(PerfFeature.Threads, Perf.Threads.Install(ref Perf.State));
            Assert.Equal((uint)Math.Clamp(Perf.Threads.Recommended(0, workers.Length) + 1, 4, 64), core());
            Patches.Revert("Signatures.Tests");

            _ = QueryPerformanceFrequency(out var frequency);
            // No worker index offset here: with it hidden, Install makes no worker hook; version.dll is asked by its path below
            Perf.State = new PerfState
            {
                ThreadAffinity = true, WorkerThreads = 8, DynamicChunking = true, SmartBatching = true, WakeAllFix = true, SpinWait = true, SpinMicroseconds = 80,
                QpcFrequency = frequency, wake_state_offset = 8,
                get_core_count = coreCount, worker_entry = entry, pfor_ctor = pfor, wake_workers = wake, worker_sleep = sleep,
            };
            Assert.Equal(PerfFeature.Threads, Perf.Threads.Install(ref Perf.State));
            Assert.Equal(9u, core());
            Assert.False(Perf.Threads.WorkersPinned); // a hidden worker index offset leaves pinning off

            // A worker's entry, pinned natively: version.dll's detour (when the built one is in the game's folder) sets the
            // calling thread's affinity to the cpu the worker's index picks, then the game's own entry runs once with the same
            // worker. Without it the entry is the stand-in's own, and the thread's affinity is as it was.
            var install = WorkersInstall();
            Assert.Equal(install != 0, Perf.Threads.PinWorkers(install, entry, workers, 8));
            var enter = (delegate* unmanaged<nint, uint>)entry;
            var worker = stackalloc byte[16];
            foreach (var index in new[] { 3, -1, 1_000_000 })
            {
                *(int*)(worker + 8) = index;
                enter((nint)worker);
                Assert.Equal(((nint)worker, 1), (*(nint*)entrySeen, *(int*)entryRuns));
                *(int*)entryRuns = 0;
                var pinned = (nint)1 << workers[(index >= 0 ? index : 0) % workers.Length];
                var mask = SetThreadAffinityMask(-2, processMask); // the process's cpus again: what the thread's were is returned
                Assert.Equal(Perf.Threads.WorkersPinned && (pinned & processMask) != 0 ? pinned : processMask, mask); // pinned, unless Windows refuses the cpu
            }
            // The descriptor cut as the settings say, everything else as the game wrote it, and the game's own called once with the very arguments
            var ctor = (delegate* unmanaged<nint, int, int, int, int, nint, nint>)pfor;
            var self = stackalloc byte[0x30];
            nint taskSystem = 0x1234;
            (int Chunk, int Job) Cut(int begin, int end, int job, int threads, int chunk, bool dynamic = true, bool smart = true)
            {
                Perf.State.DynamicChunking = dynamic;
                Perf.State.SmartBatching = smart;
                *(int*)chunkCell = chunk;
                Assert.Equal((nint)self, ctor((nint)self, begin, end, job, threads, taskSystem)); // the game is given its own descriptor
                Assert.Equal(((nint)self, begin, end, job, threads, taskSystem),
                    (*(nint*)pforSeen, *(int*)(pforSeen + 8), *(int*)(pforSeen + 12), *(int*)(pforSeen + 16), *(int*)(pforSeen + 20), *(nint*)(pforSeen + 24)));
                Assert.Equal((begin, end, threads), (*(int*)(self + 0x0C), *(int*)(self + 0x10), *(int*)(self + 0x14))); // the loop is as it was
                Assert.Equal(taskSystem, *(nint*)(self + 0x20));
                Assert.Equal((0x11111111, 0x22222222, 0x33333333), (*(int*)self, *(int*)(self + 4), *(int*)(self + 8))); // and the rest untouched
                return (*(int*)(self + 0x18), *(int*)(self + 0x1C));
            }
            Assert.Equal((-1, 3), Cut(0, 2, 0, 8, 64)); // a tiny loop runs inline...
            Assert.Equal((-1, 3), Cut(0, 2, 2, 8, 1)); // ...whatever its job type
            Assert.Equal((3, 0), Cut(0, 100, 0, 8, 64)); // fixed chunks cut to four a worker
            Assert.Equal((1, 0), Cut(0, 100, 0, 8, 1)); // only ever shrunk
            Assert.Equal((64, 0), Cut(0, 100, 0, 8, 64, dynamic: false)); // not without the setting...
            Assert.Equal((3, 0), Cut(0, 100, 0, 8, 64, smart: false)); // ...which the other one leaves alone
            Assert.Equal((64, 0), Cut(0, 7, 0, 8, 64)); // too few items to bother
            Assert.Equal((32, 2), Cut(0, 8192, 2, 8, 1)); // sixteen chunks a worker, 2 to 32 items
            Assert.Equal((2, 2), Cut(0, 4096, 2, 100, 1));
            Assert.Equal((1, 2), Cut(0, 4095, 2, 8, 1)); // under the threshold
            Assert.Equal((1, 2), Cut(0, 8192, 2, 8, 1, smart: false));
            Assert.Equal((64, 2), Cut(0, 8192, 2, 8, 64)); // only ever grown
            Assert.Equal((64, 3), Cut(0, 100, 3, 8, 64)); // serial already: left alone
            Assert.Equal((64, 0), Cut(0, 100, 0, 1, 64)); // one thread: left alone...
            Assert.Equal((64, 0), Cut(0, 2, 0, 1, 64)); // ...not even inlined
            Assert.Equal((64, 1), Cut(0, 100, 1, 8, 64)); // balanced: left alone
            Assert.Equal(16, *(int*)pforRuns);
            // ...and everywhere else exactly what Chunk decides
            uint seed = 77;
            for (var round = 0; round < 200; round++)
            {
                seed = seed * 1664525 + 1013904223;
                var count = (int)(seed % 20001);
                seed = seed * 1664525 + 1013904223;
                var (job, threads, chunk) = ((int)(seed % 3), 2 + (int)(seed >> 8) % 63, 1 + (int)(seed >> 16) % 200);
                seed = seed * 1664525 + 1013904223;
                var dynamic = (seed & 1) != 0;
                var smart = (seed & 2) != 0;
                (var expectedJob, var expectedChunk) = (job, chunk);
                Perf.Threads.Chunk(ref expectedJob, ref expectedChunk, 0, count, threads, dynamic, smart);
                Assert.Equal((expectedChunk, expectedJob), Cut(0, count, job, threads, chunk, dynamic, smart));
            }
            // A wake: the count doubled for 1 to 32 workers, and only then
            var rouse = (delegate* unmanaged<nint, int, void>)wake;
            foreach (var (count, expected) in new[] { (1, 2), (16, 32), (32, 64), (33, 33), (0, 0), (-5, -5), (1000, 1000) })
            {
                rouse(0x1234, count);
                Assert.Equal((0x1234, expected), (*(nint*)wakeSeen, *(int*)(wakeSeen + 8)));
            }
            Assert.Equal(7, *(int*)wakeRuns); // the game's own, once each
            Perf.State.WakeAllFix = false;
            rouse(0x1234, 16);
            Assert.Equal(16, *(int*)(wakeSeen + 8)); // the setting off: as it was
            Assert.Equal(8, *(int*)wakeRuns);

            // A worker's wait for work: the game's own once, with the same signal...
            var wait = (delegate* unmanaged<nint, void>)sleep;
            var signal = stackalloc byte[16];
            wait((nint)signal);
            Assert.Equal(((nint)signal, 1), (*(nint*)sleepSeen, *(int*)sleepRuns));
            // ...after a spin of the setting's length while the simulation ticks and no work came
            signal[8] = 0; // its wake state: not "work is here"
            _ = QueryPerformanceCounter(out var now);
            Perf.State.LastTickQpc = now;
            wait((nint)signal);
            _ = QueryPerformanceCounter(out var after);
            Assert.True(after - now >= 80 * frequency / 1_000_000, $"{after - now} ticks spun");
            Assert.Equal(2, *(int*)sleepRuns);
            signal[8] = 2; // signalled: no spin before it
            wait((nint)signal);
            Assert.Equal(3, *(int*)sleepRuns);
        }
        finally
        {
            _ = SetThreadAffinityMask(-2, processMask); // what the worker entry may have left: back to the process's cpus (-2: GetCurrentThread())
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
        }
    }

    /// <summary>
    /// Pacing's speed 5 batch and alert throttle end to end, on a hooked "tick command" that calls a hooked hourly update
    /// (five milliseconds each: a slow hour) and, every so many hours, the daily update. A frame holds hours up to its
    /// tick limit while the frame state lets them, and stops at the first hour that did not advance the clock, at a day
    /// boundary, with observers in the game, at a slower speed, paused, behind a modal window, or once the budget is
    /// spent; the alerts wait only in that same frame state, and while their last run is young. Input waiting in the
    /// queue cannot be given to a test thread: that guard is NextTickFits' and AlertsCanWait's alone.
    /// </summary>
    [Fact]
    public void TheSpeed5BatchAndTheAlertsStopAtEachGuard()
    {
        var page = ExecutablePage();
        nint tick = page, hourly = page + 128, daily = page + 256, idler = page + 320, timer = page + 384, alert = page + 448;
        // Cells past the code: how many hours a tick ran, the daily update and the alerts; what the stand-ins read: every how many hours a day is (0: never), whether an hour advances the clock
        nint tickRuns = page + 3000, dayEvery = page + 3008, hourlyOn = page + 3012, hourlyRuns = page + 3016, dailyRuns = page + 3020, alertRuns = page + 3024;
        var gamestate = stackalloc byte[0x40];
        var idlerState = stackalloc byte[8];
        var state = (nint)gamestate;
        *(int*)(gamestate + 0x20) = 1; // one player
        *(int*)(gamestate + 0x10) = 4; // speed 5
        *(int*)hourlyOn = 1;
        Patches.Owner = "Signatures.Tests";
        try
        {
            // The "tick command": counts its runs, calls the daily update with the game state every dayEvery-th one, the hourly update unless told the clock stands
            var code = new List<byte>();
            Bytes(code, 0x48, 0x83, 0xEC, 0x28); // sub rsp, 28h
            code.AddRange([0x49, 0xBA]);
            code.AddRange(Imm64((ulong)tickRuns)); // mov r10, tickRuns
            Bytes(code, 0x41, 0xFF, 0x02); // inc dword ptr [r10]
            Bytes(code, 0x41, 0x8B, 0x42, 0x08); // mov eax, [r10+8]: dayEvery
            Bytes(code, 0x85, 0xC0); // test eax, eax
            var noDay = code.Count;
            Bytes(code, 0x74, 0x00); // jz: patched below
            Bytes(code, 0x41, 0x8B, 0x02, 0x99, 0x41, 0xF7, 0x7A, 0x08); // mov eax, [r10]; cdq; idiv dword ptr [r10+8]: which hour of the day
            Bytes(code, 0x85, 0xD2); // test edx, edx
            var skipDay = code.Count;
            Bytes(code, 0x75, 0x00); // jnz: patched below
            code.AddRange([0x48, 0xB9]);
            code.AddRange(Imm64((ulong)state)); // mov rcx, gamestate
            Call(code, tick, daily);
            code[skipDay + 1] = (byte)(code.Count - skipDay - 2);
            code[noDay + 1] = (byte)(code.Count - noDay - 2);
            code.AddRange([0x49, 0xBA]);
            code.AddRange(Imm64((ulong)tickRuns)); // mov r10, tickRuns: r10 is not kept over a call
            Bytes(code, 0x41, 0x83, 0x7A, 0x0C, 0x00); // cmp dword ptr [r10+0Ch], 0: hourlyOn
            var noHour = code.Count;
            Bytes(code, 0x74, 0x00); // jz: patched below
            code.AddRange([0x48, 0xB9]);
            code.AddRange(Imm64((ulong)state));
            Call(code, tick, hourly);
            code[noHour + 1] = (byte)(code.Count - noHour - 2);
            Bytes(code, 0x31, 0xC0, 0x48, 0x83, 0xC4, 0x28, 0xC3); // xor eax, eax; add rsp, 28h; ret
            Put(tick, [.. code]);

            // The hourly update takes five milliseconds; the daily update and the alerts count; the idler and the speed timer only return
            code = [];
            Bytes(code, 0x48, 0x83, 0xEC, 0x28); // sub rsp, 28h
            code.AddRange([0x48, 0xB8]);
            code.AddRange(Imm64((ulong)hourlyRuns));
            Bytes(code, 0xFF, 0x00); // inc dword ptr [rax]
            Bytes(code, 0xB9, 0x05, 0x00, 0x00, 0x00); // mov ecx, 5
            code.AddRange([0x48, 0xB8]);
            code.AddRange(Imm64((ulong)NativeLibrary.GetExport(NativeLibrary.Load("kernel32.dll"), "Sleep"))); // mov rax, Sleep: too far for a relative call
            Bytes(code, 0xFF, 0xD0); // call rax
            Bytes(code, 0x48, 0x83, 0xC4, 0x28, 0xC3); // add rsp, 28h; ret
            Put(hourly, [.. code]);
            Put(daily, Counting(dailyRuns));
            Put(idler, Padding());
            Put(timer, Padding());
            Put(alert, Counting(alertRuns));

            _ = QueryPerformanceFrequency(out var frequency);
            Perf.State = new PerfState
            {
                QpcFrequency = frequency, Speed5Pacing = true, MaxTicksPerFrame = 4, FrameBudgetMs = 1_000_000, StopOnDaily = true, AlertIntervalMs = 1000,
                gamestate_speed_offset = 0x10, gamestate_num_players_offset = 0x20, idler_paused_offset = 1, idler_modal_offset = 2,
                tick_execute = tick, speed_timer = timer, idler_idle = idler, daily_update = daily, hourly_update = hourly, alert_update = alert,
            };
            Assert.Equal(PerfFeature.Pacing | PerfFeature.Alerts, Perf.Pacing.Install(ref Perf.State));
            var run = (delegate* unmanaged<nint, void>)tick;
            var see = (delegate* unmanaged<nint, byte, ulong>)idler;
            var update = (delegate* unmanaged<nint, void>)alert;
            void Frame() // as the last frame left it: the idler seen now, the counters at zero
            {
                see((nint)idlerState, 0);
                *(int*)tickRuns = *(int*)hourlyRuns = *(int*)dailyRuns = 0;
            }
            int Batch()
            {
                Frame();
                run(0);
                return *(int*)tickRuns;
            }

            Frame();
            run(0);
            Assert.Equal((4, 4, 0), (*(int*)tickRuns, *(int*)hourlyRuns, *(int*)dailyRuns)); // four hours fit: the tick limit
            Assert.Equal(4u, Perf.State.HourlySeq);
            *(int*)hourlyOn = 0;
            Assert.Equal(1, Batch()); // the clock did not move
            *(int*)hourlyOn = 1;
            *(int*)(gamestate + 0x20) = 2;
            Assert.Equal(1, Batch()); // observers in the game
            *(int*)(gamestate + 0x20) = 1;
            *(int*)(gamestate + 0x10) = 3;
            Assert.Equal(1, Batch()); // a slower speed
            *(int*)(gamestate + 0x10) = 4;
            idlerState[1] = 1;
            Assert.Equal(1, Batch()); // paused
            idlerState[1] = 0;
            idlerState[2] = 1;
            Assert.Equal(1, Batch()); // a modal window
            idlerState[2] = 0;

            *(int*)dayEvery = 2;
            Frame();
            run(0);
            Assert.Equal((2, 2, 1), (*(int*)tickRuns, *(int*)hourlyRuns, *(int*)dailyRuns)); // the day boundary ends the frame
            Perf.State.StopOnDaily = false;
            Frame();
            run(0);
            Assert.Equal((4, 4, 2), (*(int*)tickRuns, *(int*)hourlyRuns, *(int*)dailyRuns)); // ...unless asked otherwise: then the tick limit
            Perf.State.StopOnDaily = true;
            *(int*)dayEvery = 0;
            Perf.State.FrameBudgetMs = 0;
            Assert.Equal(1, Batch()); // no time left: nothing more fits
            Perf.State.FrameBudgetMs = 300;
            Perf.State.MaxTicksPerFrame = 1000;
            Assert.InRange(Batch(), 2, 999); // five milliseconds an hour: the budget ends the frame long before the tick limit
            Perf.State.MaxTicksPerFrame = 1;
            Assert.Equal(1, Batch()); // one tick a frame is no batching
            Perf.State.Speed5Pacing = false;
            Assert.Equal(1, Batch());

            // The alerts: they wait only in the frame state speed 5 batches in, and while their last run is younger than the interval
            update(0);
            update(0);
            Assert.Equal(1, *(int*)alertRuns); // the second came too soon
            *(int*)(gamestate + 0x20) = 2;
            update(0);
            Assert.Equal(2, *(int*)alertRuns); // observers in the game: every frame...
            *(int*)(gamestate + 0x20) = 1;
            update(0);
            Assert.Equal(2, *(int*)alertRuns); // ...and in again: waiting
            *(int*)(gamestate + 0x10) = 3;
            update(0);
            Assert.Equal(3, *(int*)alertRuns); // a slower speed
            *(int*)(gamestate + 0x10) = 4;
            update(0);
            Assert.Equal(3, *(int*)alertRuns);
            idlerState[1] = 1;
            update(0);
            Assert.Equal(4, *(int*)alertRuns); // paused
            idlerState[1] = 0;
            update(0);
            Assert.Equal(4, *(int*)alertRuns);
            idlerState[2] = 1;
            update(0);
            Assert.Equal(5, *(int*)alertRuns); // a modal window
            idlerState[2] = 0;
            update(0);
            Assert.Equal(5, *(int*)alertRuns);
            Perf.State.IdlerSeen -= frequency * 3; // no frame for two seconds: unknown, so every frame
            update(0);
            Assert.Equal(6, *(int*)alertRuns);
            see((nint)idlerState, 0);
            update(0);
            Assert.Equal(6, *(int*)alertRuns);
            Perf.State.LastAlertQpc -= frequency; // a second since the last run: the interval is over
            update(0);
            Assert.Equal(7, *(int*)alertRuns);
            Perf.State.AlertIntervalMs = 0;
            update(0);
            update(0);
            Assert.Equal(9, *(int*)alertRuns); // no throttling asked for
        }
        finally
        {
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
        }
    }

    [UnmanagedCallersOnly]
    private static void ThrowFromNative(nint argument) => throw new InvalidOperationException(_boom);

    /// <summary>hm_perf_workers_install of the version.dll built into the game's folder, when there is one; else 0.</summary>
    private static nint WorkersInstall() =>
        NativeLibrary.TryLoad(Path.Combine(InstalledGame.Dir, "version.dll"), out var version) && NativeLibrary.TryGetExport(version, "hm_perf_workers_install", out var install) ? install : 0;

    private static string _boom = "";

    /// <summary>
    /// The navy's daily update failing on the helper thread, on a "navy" that jumps into managed code which throws: the
    /// main thread's wait still ends, the failure is logged once, the day is counted, and the next day runs the same.
    /// </summary>
    [Fact]
    public void AFailingNavyUpdateOnTheHelperThreadDoesNotHang()
    {
        var page = ExecutablePage();
        nint air = page, navy = page + 64, daily = page + 128, hourly = page + 192, manager = page + 512, airRuns = page + 3000, navyRuns = page + 3004;
        var gamestate = stackalloc nint[2];
        gamestate[1] = manager; // where gamestate_navy_offset says the navy manager is
        Patches.Owner = "Signatures.Tests";
        try
        {
            Put(air, Counting(airRuns));
            Put(navy, [0x48, 0xB8, .. Imm64((ulong)navyRuns), 0xFF, 0x00, 0x48, 0xB8, .. Imm64((ulong)(delegate* unmanaged<nint, void>)&ThrowFromNative), 0xFF, 0xE0]); // counts, then jumps into the thrower
            var code = new List<byte>();
            code.AddRange([0x48, 0x83, 0xEC, 0x28]); // sub rsp, 28h
            Call(code, daily, air);
            code.AddRange([0x48, 0xB9]); // mov rcx, manager
            code.AddRange(BitConverter.GetBytes((ulong)manager));
            Call(code, daily, navy);
            code.AddRange([0x48, 0x83, 0xC4, 0x28, 0xC3]); // add rsp, 28h; ret
            Put(daily, [.. code]);
            Put(hourly, Padding());

            var state = (nint)gamestate;
            var run = (delegate* unmanaged<nint, void>)daily;
            Perf.State = new PerfState
            {
                QpcFrequency = 10_000_000, DailyConcurrency = true, gamestate_navy_offset = 8,
                daily_update = daily, hourly_update = hourly, air_daily = air, navy_daily = navy,
            };
            Assert.Equal(PerfFeature.Dag, Perf.Pacing.Install(ref Perf.State));
            _boom = $"the navy's daily update failed {Guid.NewGuid():N}";

            run(state); // the helper's call throws: logged, the wait ends, the day goes on
            Assert.Equal((1, 1), (*(int*)airRuns, *(int*)navyRuns)); // the navy's own, once: not again from the main thread
            Assert.Equal(1u, Perf.State.DailySeq);
            Assert.False(Perf.State.InDaily);
            run(state); // and the next day the same
            Assert.Equal((2, 2), (*(int*)airRuns, *(int*)navyRuns));
            Assert.Equal(2u, Perf.State.DailySeq);

            // The writer keeps the file open: read with the same sharing.
            using var file = new FileStream(Path.Combine(Loader.ModsDir, "LogOutput.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var text = new StreamReader(file).ReadToEnd();
            Assert.Equal(2, text.Split($"perf: the navy's daily update (helper thread): System.InvalidOperationException: {_boom}").Length); // once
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

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessAffinityMask(nint process, out nint processMask, out nint systemMask);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint SetThreadAffinityMask(nint thread, nint mask);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryPerformanceCounter(out long now);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryPerformanceFrequency(out long frequency);
}
