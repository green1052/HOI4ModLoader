using System.Runtime.InteropServices;

namespace HOI4ModLoader;

/// <summary>What is running, one bit per feature: the loader's "perf: 0x..." log line shows the mask of the `PerfFeature` bits.</summary>
[Flags]
internal enum PerfFeature
{
    Power = 1 << 0, Mimalloc = 1 << 1, Vfs = 1 << 2, Zlib = 1 << 3, Threads = 1 << 4, ReadCache = 1 << 5, AiLpt = 1 << 6,
    Pacing = 1 << 7, Alerts = 1 << 8, Dag = 1 << 9, ModCache = 1 << 10, Sqrt = 1 << 11, Simd = 1 << 12,
}

/// <summary>
/// What the perf features share: the [Perf] settings, where the game's functions are and the struct offsets read from
/// its code, and the tick bookkeeping of <see cref="Perf.Pacing"/>. Game threads read it; only the main thread writes
/// the tick counters, as the game ticks there.
/// </summary>
internal struct PerfState
{
    public bool Mimalloc, ThreadAffinity, AllowSmt, DynamicChunking, WakeAllFix, SpinWait, SmartBatching, ReadonlyCache, AiScheduling,
        Speed5Pacing, StopOnDaily, DailyConcurrency, ModTriggerCache, StartupFileCache, ZlibNg, MathTable, SimdLookups;
    public int WorkerThreads, SpinMicroseconds, FrameBudgetMs, MaxTicksPerFrame, AlertIntervalMs;

    /// <summary>The game's functions: all found before any hook is made, or none (Sig.Find throws).</summary>
    public nint free_base, malloc_base, calloc_base, realloc_base, msize_base, get_core_count, worker_entry, pfor_ctor, wake_workers, worker_sleep,
        hourly_update, daily_update, supply_update, ai_update, aicore_parallel, adjacency_check, tick_execute, speed_timer, idler_idle, alert_update,
        air_daily, navy_daily, decision_available, z_deflate_init2, z_deflate, z_deflate_reset, z_deflate_end, z_inflate_init2, z_inflate_init,
        z_inflate, z_inflate_reset, z_inflate_end, sqrt_int, modifier_get_value, var_map_find;

    /// <summary>Struct offsets as <see cref="PerfOffsets"/> read them from the game's code. 0: a game update hid one.</summary>
    public int worker_index_offset, worker_priority_offset, wake_state_offset, gamestate_speed_offset, gamestate_num_players_offset, idler_paused_offset,
        idler_modal_offset, gamestate_navy_offset, modifier_stride, modifier_dlc_mask_offset, modifier_flags_offset;
    public nint modifier_defs_ptr_addr;

    public long QpcFrequency;
    public bool Multiplayer;

    // ---- Perf.Pacing's tick bookkeeping ----
    public uint HourlySeq, DailySeq;
    public long LastTickQpc; // read on worker threads while the main thread writes: volatile
    public ulong HourlyEma; // the length of an hourly tick in QPC ticks: an eighth of the newest each time
    public nint Gamestate, Idler; // the game state and idler the last frame touched...
    public long GamestateSeen, IdlerSeen; // ...and when, in QPC ticks
    public long LastAlertQpc;
    public bool InDaily; // a daily update is running: the navy's beside the air's
    public nint DailyGamestate, NavyDagDone;
}

/// <summary>
/// The performance features ported from HOI4-MT (MIT). <see cref="Install"/> binds their settings, finds what they hook
/// in the game, and installs them module by module: <see cref="Threads"/>, <see cref="Caches"/>, <see cref="Pacing"/>,
/// <see cref="Leaf"/>, <see cref="Vfs"/> and <see cref="Zlib"/>, each in its Perf.*.cs. Only the heap's mimalloc hooks and
/// the task workers' thread entry are native code (version.dll's hm_perf_alloc_install and hm_perf_workers_install).
/// </summary>
internal static unsafe partial class Perf
{
    // ---- what perf hooks; the CRT's free, malloc and calloc are Allocator's signatures ----

    /// <summary>_realloc_base.</summary>
    [Signature] public const string ReallocSig = "48 89 5C 24 08 57 48 83 EC 20 48 8B DA 48 8B F9 48 85 C9 75 0A 48 8B CA E8 ?? ?? ?? ??";
    /// <summary>_msize_base.</summary>
    [Signature] public const string MsizeSig = "48 83 EC 28 48 85 C9 75 19 E8 ?? ?? ?? ?? C7 00 16 00 00 00 E8 ?? ?? ?? ?? 48 83 C8 FF 48 83 C4 28 C3";
    /// <summary>The task system's core count: the game starts one worker fewer than this.</summary>
    [Signature] public const string GetCoreCountSig = "48 83 EC 28 E8 ?? ?? ?? ?? B9 04 00 00 00 3B C1 0F 42 C1 48 83 C4 28";
    /// <summary>CPdxParallelFor's constructor: a loop's chunks are decided here.</summary>
    [Signature] public const string ParallelForCtorSig = "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 30 48 8B 5C 24 68 41 8B E9 41 8B F0";
    /// <summary>A worker thread's entry (worker object): reads the worker's index and priority.</summary>
    [Signature] public const string WorkerEntrySig = "48 89 5C 24 18 48 89 6C 24 20 56 57 41 54 41 56 41 57 48 83 EC 40 48 8B D9";
    /// <summary>A worker's wait for work: it sleeps unless its wake state is 2.</summary>
    [Signature] public const string WorkerSleepSig = "40 53 48 83 EC 20 48 8B D9 E8 ?? ?? ?? ?? 85 C0 75 5D 8B 43 4C 3D FF FF FF 7F 74 43";
    /// <summary>Wakes a number of workers of a priority bucket.</summary>
    [Signature] public const string WakeWorkersSig = "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 8B 41 18 48 8B F1 90 3B D0 7C 3E";
    /// <summary>CGameState's hourly update.</summary>
    [Signature] public const string HourlyUpdateSig = "48 89 5C 24 20 55 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 F0 EF FF FF";
    /// <summary>CGameState's daily update: the air and navy daily updates run from it.</summary>
    [Signature] public const string DailyUpdateSig = "40 55 53 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 C8 48 81 EC 38 01 00 00 0F 29 B4 24 20 01 00 00 4C 8B E9 48 8D 15 ?? ?? ?? ??";
    /// <summary>The supply update.</summary>
    [Signature] public const string SupplyUpdateSig = "48 8B C4 88 50 10 48 89 48 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 98";
    /// <summary>The AI update, which hands out the AI cores.</summary>
    [Signature] public const string AiUpdateSig = "40 55 53 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 E1 48 81 EC D8 00 00 00 48 8B F2";
    /// <summary>The AI cores' parallel update: one task per AI core.</summary>
    [Signature] public const string AiCoreParallelSig = "48 89 5C 24 08 57 48 83 EC 30 48 8B D9 41 B9 01 00 00 00 4C 8D 05 ?? ?? ?? ?? 33 D2 48 8D 4C 24 20 E8 ?? ?? ?? ??";
    /// <summary>Whether two provinces are adjacent: read-only, so its results can be cached for a pass.</summary>
    [Signature] public const string AdjacencyCheckSig = "48 89 5C 24 10 55 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 30 FF FF FF 48 81 EC D0 01 00 00 49 8B F0 4C 8B E2";
    /// <summary>CTickCommand::Execute: one game hour.</summary>
    [Signature] public const string TickExecuteSig = "4C 8B DC 49 89 5B 08 49 89 6B 18 49 89 73 20 57 41 54 41 55 41 56 41 57 48 83 EC 50 80 3D ?? ?? ?? ?? 00";
    /// <summary>CGameState::UpdateSpeedTimer(gamestate, dt): reads the game's speed.</summary>
    [Signature] public const string SpeedTimerSig = "48 89 5C 24 10 48 89 74 24 18 57 48 83 EC 70 0F 29 74 24 60 0F 29 7C 24 50 44 0F 29 44 24 40 0F 28 F9 48 8B F1";
    /// <summary>CIdler::Idle(idler, flag): skips the speed timer while the game is paused or a modal window is up.</summary>
    [Signature] public const string IdlerIdleSig = "48 8B C4 88 50 10 55 53 56 57 41 54 41 55 41 56 41 57 48 8D 68 98";
    /// <summary>The alert manager's update.</summary>
    [Signature] public const string AlertUpdateSig = "48 89 5C 24 08 55 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 B0 48 81 EC 50 01 00 00 48 8B F1";
    /// <summary>The air's daily update.</summary>
    [Signature] public const string AirDailySig = "48 8B C4 48 89 58 20 48 89 50 10 48 89 48 08 55 56 57 41 54 41 55 41 56 41 57 48 8D 68 A1 48 81 EC E0 00 00 00";
    /// <summary>The navy's daily update (navy manager).</summary>
    [Signature] public const string NavyDailySig = "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 30 48 8B F1 BF 01 00 00 00 44 8B CF 4C 8D 05 ?? ?? ?? ?? 33 D2";
    /// <summary>Whether a decision is available to a country: read-only, so its result can be cached for a pass.</summary>
    [Signature] public const string DecisionAvailableSig = "4C 8B DC 49 89 5B 10 49 89 73 18 57 48 81 EC F0 00 00 00 48 8B F2 48 8B D9 48 83 B9 E0 03 00 00 00 0F 84 ?? ?? ?? ??";
    /// <summary>deflateInit2_.</summary>
    [Signature] public const string DeflateInit2Sig = "40 53 57 41 54 41 56 41 57 48 83 EC 20 48 8B 84 24 80 00 00 00";
    /// <summary>deflate.</summary>
    [Signature] public const string DeflateSig = "40 53 57 41 56 48 83 EC 20 44 8B F2 48 8B F9 48 85 C9 0F 84 ?? ?? ?? ??";
    /// <summary>deflateReset.</summary>
    [Signature] public const string DeflateResetSig = "48 89 5C 24 10 57 48 83 EC 20 48 8B D9 48 85 C9 0F 84 ?? ?? ?? ?? 48 8B 79 28";
    /// <summary>deflateEnd.</summary>
    [Signature] public const string DeflateEndSig = "48 89 5C 24 08 57 48 83 EC 20 48 8B D9 48 85 C9 0F 84 ?? ?? ?? ??";
    /// <summary>inflateInit2_.</summary>
    [Signature] public const string InflateInit2Sig = "40 53 57 48 83 EC 28 8B FA 48 8B D9 4D 85 C0 0F 84 ?? ?? ?? ??";
    /// <summary>inflateInit_.</summary>
    [Signature] public const string InflateInitSig = "40 53 48 83 EC 20 48 8B D9 48 85 D2 0F 84 ?? ?? ?? ?? 80 3A 31";
    /// <summary>inflate.</summary>
    [Signature] public const string InflateSig = "89 54 24 10 53 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 58 8B FA";
    /// <summary>inflateEnd.</summary>
    [Signature] public const string InflateEndSig = "40 53 48 83 EC 20 48 8B D9 48 85 C9 74 3D 48 8B 41 28 48 85 C0";
    /// <summary>inflateReset.</summary>
    [Signature] public const string InflateResetSig = "48 8B C1 48 85 C9 0F 84 ?? ?? ?? ?? 48 8B 49 28 48 85 C9 74 7A";
    /// <summary>An integer square root: the result goes through the first argument.</summary>
    [Signature] public const string SqrtIntSig = "40 53 48 83 EC 20 48 8B D9 85 D2 7F 10 48 C7 01 00 00 00 00";
    /// <summary>CModifier::GetValue: adds up a modifier's definition values.</summary>
    [Signature] public const string ModifierGetValueSig = "48 89 5C 24 18 48 89 74 24 20 57 48 83 EC 20 4C 63 49 0C 33 FF";
    /// <summary>A variable map's lookup (its hash is in the code).</summary>
    [Signature] public const string VariableMapFindSig = "48 89 5C 24 18 55 57 41 56 48 83 EC 50 8B 42 08 48 8B EA 4C 8B 0A 4C 8B F1 48 C7 44 24 70 00 00 00 00 41 BB C5 9D 1C 81 85 C0 7E 31 44 8B D0 90 45 0F B6 01 4D 8D 49 01 41 8D 40 20 0F B6 C8 41 8D 50 BF 80 FA 19 41 0F 47 C8 0F B6 C1 41 33 C3 44 69 D8 93 01 00 01 49 83 EA 01 75 D3 49 63 4E 2C";

    private static readonly Logger Log = new("Perf");

    /// <summary>What perf's patches are recorded against: never a plugin's id, so no reload reverts them.</summary>
    private const string Owner = "HOI4ModLoader.Perf";

    internal static PerfState State;

    /// <summary>Multiplayer (lockstep), as Loader.FollowMultiplayer last said: what would desync vanilla clients reads it.</summary>
    internal static bool Multiplayer
    {
        get => Volatile.Read(ref State.Multiplayer);
        set => Volatile.Write(ref State.Multiplayer, value);
    }

    /// <summary>
    /// Installs the perf features. Binds every setting first, so a game update or a broken bootstrap costs the features
    /// and nothing else: it throws, and the caller logs it. Runs once, before the plugins load.
    /// </summary>
    internal static void Install(ConfigFile config)
    {
        ref var s = ref State;
        var enabled = config.Bind("Perf", "Enabled", true,
            "The performance features ported from HOI4-MT: mimalloc, worker threads on their own cores, faster saves, speed 5 frame pacing. Off: none is installed. Takes effect at the next start.");
        s.Mimalloc = config.Bind("Perf", "Mimalloc", true,
            "Route the game's heap through mimalloc instead of its own allocator. On by default: mimalloc once turned a use-after-free in the game into a crash in the graphics driver (October 2026), so freed pages are now never purged and nothing is collected at exit, and the crash dump of 2026-12-27 did not blame it; it was measured 2.5 % slower than the Windows heap at speed 5 in October. Set it to False if the game crashes inside the graphics driver.");
        s.ThreadAffinity = config.Bind("Perf", "ThreadAffinity", true,
            "Choose the worker count and their cores from the CPU layout, pin each to its core, and the main thread to its. On by default: the game runs 10 task workers, so pinning them as though there were 6 leaves two workers on each of 5 CPUs on a 6-core machine; WorkerThreads chooses the count. Turn it off if the game crashes in the graphics driver.");
        s.WorkerThreads = config.Bind("Perf", "WorkerThreads", 0, "Worker threads. 0: one per core other than the main thread's.");
        s.AllowSmt = config.Bind("Perf", "AllowSmt", false, "Also use the second thread of each core (SMT, hyper-threading).");
        s.DynamicChunking = config.Bind("Perf", "DynamicChunking", true, "Cut parallel work into chunks that fit the workers, so none waits at the end for one giant chunk.");
        s.WakeAllFix = config.Bind("Perf", "WakeAllFix", true,
            "Wake as many workers as there are tasks: the game wakes half. On by default: it doubles a wake count that the game halves on purpose, and the crash dump of 2026-12-27 linked it to two workers using the D3D11 context at once, which corrupted the NVIDIA driver's command ring. Turn it off if the game crashes in the graphics driver.");
        s.SpinWait = config.Bind("Perf", "SpinWait", true,
            "A worker about to sleep first waits briefly for work while the simulation runs: a kernel wake costs far more.");
        s.SpinMicroseconds = config.Bind("Perf", "SpinMicroseconds", 80, "How long such a worker waits for work before it sleeps, in microseconds.");
        s.SmartBatching = config.Bind("Perf", "SmartBatching", true,
            "Tiny loops run inline instead of as tasks; large one-item tasks hand out several items at a time.");
        s.ReadonlyCache = config.Bind("Perf", "ReadonlyCache", true,
            "Reuse the results of read-only adjacency checks during the supply and AI passes.");
        s.AiScheduling = config.Bind("Perf", "AiScheduling", true, "Hand out the AI cores longest task first.");
        s.Speed5Pacing = config.Bind("Perf", "Speed5Pacing", true, "At speed 5 in single player, run several game hours in one drawn frame.");
        s.FrameBudgetMs = config.Bind("Perf", "FrameBudgetMs", 42, "How many milliseconds of game hours one frame may hold at speed 5.");
        s.MaxTicksPerFrame = config.Bind("Perf", "MaxTicksPerFrame", 6, "The most game hours to run in one frame at speed 5.");
        s.StopOnDaily = config.Bind("Perf", "StopOnDaily", true, "End a frame's extra game hours at a day boundary.");
        s.AlertIntervalMs = config.Bind("Perf", "AlertIntervalMs", 100, "Update the alerts at most this often, in milliseconds. 0: every frame.");
        s.DailyConcurrency = config.Bind("Perf", "DailyConcurrency", true, "Run the navy's daily update beside the air's.");
        s.ModTriggerCache = config.Bind("Perf", "ModTriggerCache", true, "Reuse decision availability results during the same passes.");
        s.StartupFileCache = config.Bind("Perf", "StartupFileCache", true,
            "Cache the file metadata of the game and workshop folders until the first hour ticks: a faster startup.");
        s.ZlibNg = config.Bind("Perf", "ZlibNg", true, "Compress and decompress saves with zlib-ng instead of zlib.");
        s.MathTable = config.Bind("Perf", "MathTable", true, "Take integer square roots from a table.");
        s.SimdLookups = config.Bind("Perf", "SimdLookups", true, "Look up a modifier's value without branches, and variables with SIMD.");
        if (!enabled) return;

        Allocator.Resolve(); // before the native hooks rewrite the heap functions, whose patterns then no longer match
        s.free_base = Allocator.FreeAddress;
        s.malloc_base = Allocator.MallocAddress;
        s.calloc_base = Allocator.CallocAddress;
        s.realloc_base = Sig.Find(ReallocSig);
        s.msize_base = Sig.Find(MsizeSig);

        // Lockstep: these change the order things run in, which would desync vanilla clients (speed 5 pacing turns itself
        // off). A session entered from the menu is caught later, by Loader.FollowMultiplayer through SetMultiplayer.
        if (Loader.Multiplayer)
        {
            s.AiScheduling = s.ReadonlyCache = s.ModTriggerCache = s.DailyConcurrency = false;
            Log.Info("perf: multiplayer, so AI scheduling, the read-only and decision caches and the daily concurrency are off");
        }
        Multiplayer = Loader.Multiplayer;
        _ = QueryPerformanceFrequency(out s.QpcFrequency);

        var bits = Power();
        if (s.Mimalloc) bits |= Mimalloc();
        s.get_core_count = Sig.Find(GetCoreCountSig);
        s.worker_entry = Sig.Find(WorkerEntrySig);
        s.pfor_ctor = Sig.Find(ParallelForCtorSig);
        s.wake_workers = Sig.Find(WakeWorkersSig);
        s.worker_sleep = Sig.Find(WorkerSleepSig);
        s.hourly_update = Sig.Find(HourlyUpdateSig);
        s.daily_update = Sig.Find(DailyUpdateSig);
        s.supply_update = Sig.Find(SupplyUpdateSig);
        s.ai_update = Sig.Find(AiUpdateSig);
        s.aicore_parallel = Sig.Find(AiCoreParallelSig);
        s.adjacency_check = Sig.Find(AdjacencyCheckSig);
        s.tick_execute = Sig.Find(TickExecuteSig);
        s.speed_timer = Sig.Find(SpeedTimerSig);
        s.idler_idle = Sig.Find(IdlerIdleSig);
        s.alert_update = Sig.Find(AlertUpdateSig);
        s.air_daily = Sig.Find(AirDailySig);
        s.navy_daily = Sig.Find(NavyDailySig);
        s.decision_available = Sig.Find(DecisionAvailableSig);
        s.z_deflate_init2 = Sig.Find(DeflateInit2Sig);
        s.z_deflate = Sig.Find(DeflateSig);
        s.z_deflate_reset = Sig.Find(DeflateResetSig);
        s.z_deflate_end = Sig.Find(DeflateEndSig);
        s.z_inflate_init2 = Sig.Find(InflateInit2Sig);
        s.z_inflate_init = Sig.Find(InflateInitSig);
        s.z_inflate = Sig.Find(InflateSig);
        s.z_inflate_reset = Sig.Find(InflateResetSig);
        s.z_inflate_end = Sig.Find(InflateEndSig);
        s.sqrt_int = Sig.Find(SqrtIntSig);
        s.modifier_get_value = Sig.Find(ModifierGetValueSig);
        s.var_map_find = Sig.Find(VariableMapFindSig);
        PerfOffsets.Resolve(ref s);

        var owner = Patches.Owner;
        try
        {
            bits |= Module("Threads", Threads.Install);
            bits |= Module("Caches", Caches.Install);
            bits |= Module("Pacing", Pacing.Install);
            bits |= Module("Leaf", Leaf.Install);
            bits |= Module("Vfs", Vfs.Install);
            bits |= Module("Zlib", Zlib.Install);
        }
        finally { Patches.Owner = owner; }
        Log.Info($"perf: 0x{(int)bits:X}");
    }

    /// <summary>
    /// Tells the features whether this is a multiplayer session: what changes the order things run in (AI scheduling,
    /// the read-only and decision caches, the daily concurrency) goes off there and then, and on again in single player.
    /// </summary>
    internal static void SetMultiplayer(bool on) => Multiplayer = on;

    /// <summary>
    /// Keeps Windows from slowing the game down while it is in the background or on battery.
    /// Returns 0 when Windows refused.
    /// </summary>
    private static PerfFeature Power()
    {
        const int processPowerThrottling = 4;
        var state = new PowerThrottling { Version = 1, ControlMask = 1, StateMask = 0 }; // EXECUTION_SPEED: off
        if (!SetProcessInformation(-1, processPowerThrottling, ref state, (uint)sizeof(PowerThrottling))) return 0; // -1: GetCurrentProcess()
        // Windows 11 keeps the game's own timer resolution then; older ones refuse, which does not matter.
        state.ControlMask = 4; // IGNORE_TIMER_RESOLUTION
        _ = SetProcessInformation(-1, processPowerThrottling, ref state, (uint)sizeof(PowerThrottling));
        return PerfFeature.Power;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling { public uint Version, ControlMask, StateMask; } // PROCESS_POWER_THROTTLING_STATE

    /// <summary>
    /// The game's heap through mimalloc: version.dll hooks the CRT's five allocation functions (hm_perf_alloc_install).
    /// The game's first bytes of each are taken before the hooks go in, and recorded once they are, so signature scans
    /// still match them.
    /// </summary>
    private static PerfFeature Mimalloc()
    {
        var export = GetProcAddress(GetModuleHandleW("version.dll"), "hm_perf_alloc_install"); // ours: the one in the game's folder
        if (export == 0)
        {
            Log.Error("perf: version.dll has no hm_perf_alloc_install: mimalloc stays off; rebuild bootstrap\\");
            return 0;
        }
        Span<nint> functions = [Allocator.FreeAddress, Allocator.MallocAddress, Allocator.CallocAddress, State.realloc_base, State.msize_base];
        Span<byte> first = stackalloc byte[5 * 16];
        for (var i = 0; i < functions.Length; i++) new ReadOnlySpan<byte>((void*)functions[i], 16).CopyTo(first[(16 * i)..]);
        if (((delegate* unmanaged<nint, nint, nint, nint, nint, int>)export)(functions[0], functions[1], functions[2], functions[3], functions[4]) != 1)
        {
            Log.Error("perf: version.dll could not hook the game's heap functions: mimalloc stays off");
            return 0;
        }
        lock (Image.Gate)
            for (var i = 0; i < functions.Length; i++)
                if (Patches.Originals.TryAdd(functions[i], first[(16 * i)..].ToArray())) Patches.OriginalsVersion++;
        return PerfFeature.Mimalloc;
    }

    private delegate PerfFeature PerfModule(ref PerfState state);

    /// <summary>
    /// Installs one module under its own patch owner: when it throws, its hooks are reverted, "perf: &lt;module&gt;: ..."
    /// is logged, and only that module is skipped.
    /// </summary>
    private static PerfFeature Module(string name, PerfModule install)
    {
        Patches.Owner = $"{Owner}.{name}";
        try { return install(ref State); }
        catch (Exception e)
        {
            Patches.Revert(Patches.Owner);
            Log.Error($"perf: {name.ToLowerInvariant()}: {e.Message}");
            return 0;
        }
    }

    /// <summary>The crash log's name for a hook the game calls as a raw function pointer: what Patches.Hook gives its own.</summary>
    private static nint Crumb(nint at) => Breadcrumb.Label($"{Patches.Owner} hook {Breadcrumb.Where(at)}");

    private static long Now()
    {
        _ = QueryPerformanceCounter(out var now);
        return now;
    }

    [LibraryImport("kernel32.dll")]
    [SuppressGCTransition]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryPerformanceCounter(out long now);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryPerformanceFrequency(out long frequency);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(nint process, int informationClass, ref PowerThrottling information, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetProcAddress(nint module, [MarshalAs(UnmanagedType.LPStr)] string name);
}
