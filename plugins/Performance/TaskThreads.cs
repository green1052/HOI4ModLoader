using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// How the game's task threads are run. Its task system has a lane per priority (above normal, normal, low) of workers;
/// each pops tasks from its own queue, then its lane's, and sleeps on its slot when there is nothing to do. Here each lane
/// gets no more workers than the CPU can use, a wake-up reaches only the workers it needs, and a wait for work spins for a
/// moment before it gives up the thread.
/// </summary>
internal static unsafe partial class TaskThreads
{
    internal readonly record struct Settings(
        bool TaskWaitBackoff, bool WorkerScoutYield, int WorkerSpinHoldUs, int NormalWorkerCap, int LowWorkerCap, bool PinHybridCores,
        bool WorkerWakeNFix, bool WorkerWakeStormFix, bool WorkerWakeCascade, bool AntiBgThrottle);

    [Function(CallingConventions.Microsoft)] internal delegate nint TaskInitFn(nint manager, nint name, int normal, int low);
    [Function(CallingConventions.Microsoft)] internal delegate nint CreateWorkerFn(nint manager, nint name, int priority, nint threadDescription);
    [Function(CallingConventions.Microsoft)] internal delegate void TaskWaitFn(nint task);
    [Function(CallingConventions.Microsoft)] internal delegate void HourlyTickFn(nint gameState);
    [Function(CallingConventions.Microsoft)] internal delegate byte TryPopFn(nint worker, ref nint task);
    [Function(CallingConventions.Microsoft)] internal delegate void WakeFn(nint lane, int mode);
    [Function(CallingConventions.Microsoft)] internal delegate void WakeNFn(nint lane, int count);

    // ---- CTaskSystem: a lane per priority, 0x2C0 bytes each from +0x100 ----
    private const int LaneBase = 0x100, LaneSize = 0x2C0;
    private const int LaneSlotCount = 0x18, LaneActive = 0x40, LaneScouts = 0x80, LaneWorkerCount = 0x288, LaneGlobalQueue = 0x298;
    private const int GlobalQueue = 0x80, QueueTail = 0x40; // a task queue: its head at 0 and its tail at 0x40, as ints
    // ---- a wake slot, one per worker: its state byte is 0 awake, 1 sleeping, 2 notified ----
    private const int SlotSize = 0xA0, SlotState = 0x98;
    // ---- CTaskWorker: the system, its thread (a record whose first qword is the handle), the stop byte, its index in its lane, its own queue ----
    private const int WorkerManager = 0x00, WorkerThread = 0x08, WorkerStop = 0x13, WorkerIndex = 0x38, WorkerQueue = 0x100;
    private const int ScoutPauses = 16;

    private static Settings _cfg;
    private static Logger _log = null!;
    private static Cpu.Layout _cpu = null!;

    private static int FastSlots;              // the normal priority workers counted as the simulation's own
    private static long TicksPerUs = 3500, SpinFast, SpinSlow, RecentWorkWindow, WorkStampStride;
    private static bool HasWaitpkg, _splitWorkers, _fastPop, _cascadeActive;
    private static int _priority, _taskStateObject, _taskState;
    private static int _inHourlyTick, _normalWorkers, _clampedNormal;
    private static ulong _lastWork;
    [ThreadStatic] private static ulong _threadLastWork;
    private static readonly int[] LaneHolding = new int[3 * 16]; // workers of a lane spinning for work
    private static readonly object SlowThreads = new();
    private static uint[] _slowThreadIds = []; // the threads steered to the slow cores, published whole

    /// <summary>Whether the workers are split over fast and slow cores (the setting, on a CPU with both).</summary>
    internal static bool SplitWorkers => _splitWorkers;

    /// <summary>How many normal priority workers count as the simulation's own: the fast ones.</summary>
    internal static int SteeredFastSlots => FastSlots;

    /// <summary>The worker count CTaskManager::Init was last held to, 0 before that (or with no cap).</summary>
    internal static int ClampedNormalWorkers => Volatile.Read(ref _clampedNormal);

    /// <summary>Whether the calling thread is a worker steered to the slow cores; false for every other thread.</summary>
    [ThreadStatic] private static int _threadClass; // 0 not looked up yet, 1 fast, 2 slow

    internal static bool OnSlowCore
    {
        get
        {
            var known = _threadClass;
            if (known != 0) return known == 2;
            var id = Kernel.GetCurrentThreadId();
            var slow = false;
            foreach (var steered in Volatile.Read(ref _slowThreadIds)) if (steered == id) { slow = true; break; }
            _threadClass = slow ? 2 : 1;
            return slow;
        }
    }

    private static void RememberSlowThread(nint thread)
    {
        var id = Kernel.GetThreadId(thread);
        lock (SlowThreads)
        {
            if (_slowThreadIds.Contains(id)) return;
            Volatile.Write(ref _slowThreadIds, [.. _slowThreadIds, id]);
        }
    }

    private static IHook<TaskInitFn>? _init;
    private static IHook<CreateWorkerFn>? _create;
    private static IHook<TaskWaitFn>? _wait;
    private static IHook<HourlyTickFn>? _hourly;
    private static IHook<TryPopFn>? _pop;
    private static IHook<WakeFn>? _wake;
    private static IHook<WakeNFn>? _wakeN;
    private static delegate* unmanaged<nint, nint*, byte> _localPop, _globalPop;
    private static delegate* unmanaged<nint, void> _wakeSlot;
    private static delegate* unmanaged<nint, int, void> _gameWake;
    private static nint _hourlyWaitLabel;

    /// <summary>Installs each part on its own: one that fails is logged and off, the rest stay on.</summary>
    internal static void Install(Settings settings, Logger log)
    {
        _cfg = settings;
        _log = log;
        _cpu = Cpu.Info;
        FastSlots = Math.Max(Cpu.SafeNormalWorkerCap(_cpu), 2);
        TicksPerUs = _cpu.TscKhz is >= 500_000 and <= 20_000_000 ? Math.Clamp((long)_cpu.TscKhz / 1000, 1000, 10000) : 3500;
        HasWaitpkg = _cpu.Waitpkg && Instructions.HasWait;
        _splitWorkers = settings.PinHybridCores && _cpu.Asymmetric;
        // The spin hold: off by the setting, and on a CPU whose cores differ (spinning workers would starve its fast ones).
        if (settings.WorkerSpinHoldUs == 0 || Cpu.SpinHoldDisabled(_cpu)) SpinFast = SpinSlow = 0;
        else
        {
            SpinFast = TicksPerUs * Math.Min(settings.WorkerSpinHoldUs, 2000);
            SpinSlow = HasWaitpkg ? TicksPerUs * Math.Min(settings.WorkerSpinHoldUs / 4, 200) : 0;
        }
        RecentWorkWindow = TicksPerUs * 2000;
        WorkStampStride = TicksPerUs * 100;

        var on = new List<string>();
        Part.Try(_log, "the main thread's cores", () => { if (SplitWorkers) { Cpu.SteerCurrentToFastCores(true); on.Add("main thread on the fast cores"); } });
        Part.Try(_log, "the game's priority", () => { if (settings.AntiBgThrottle && !_cpu.Wine) { Cpu.DisableBackgroundThrottle(); on.Add("no background throttle"); } });
        Part.Try(_log, "the worker's priority field", () => _priority = FieldAfter(Sig.Find(Signatures.WorkerEntry), [0x8B, 0x4B], 0x50));
        Part.Try(_log, "the hourly tick", () => { InstallHourlyTick(); on.Add("hourly tick"); });
        if (settings.TaskWaitBackoff) Part.Try(_log, "the task waits", () => { InstallWaits(); on.Add("task waits"); });
        Part.Try(_log, "the worker cap", () => { InstallCap(); on.Add($"worker cap {Caps(_cfg.NormalWorkerCap, _cfg.LowWorkerCap, _cpu)}"); });
        if (SplitWorkers) Part.Try(_log, "the workers' cores", () => { InstallWorkerCores(); on.Add("workers on their cores"); });
        Part.Try(_log, "the single wake-up", () => _wakeSlot = (delegate* unmanaged<nint, void>)Sig.Find(Signatures.WakeSlot));
        if (settings.WorkerWakeStormFix) Part.Try(_log, "waking one worker", () => { InstallWakeOne(); on.Add("one worker per wake-up"); });
        if (settings.WorkerScoutYield) Part.Try(_log, "the worker pop", () => { InstallPop(); on.Add("workers take work without the scout count"); });
        if (settings.WorkerWakeNFix) Part.Try(_log, "the bounded wake-up", () => { InstallWakeN(); on.Add("bounded wake-ups"); });
        log.Info($"{_cpu.LogicalCpus} CPUs ({(SplitWorkers ? "fast and slow cores" : "all alike")}), {FastSlots} workers for the simulation{(on.Count > 0 ? ", " + string.Join(", ", on) : "")}");
    }

    /// <summary>The byte after the first <paramref name="opcode"/> in the game's code at <paramref name="at"/>: a struct field's offset as the code reads it. 0 when there is none.</summary>
    internal static int FieldAfter(nint at, byte[] opcode, int within)
    {
        var code = new ReadOnlySpan<byte>((void*)at, within);
        for (var i = 0; i + opcode.Length < code.Length; i++)
        {
            var found = true;
            for (var k = 0; k < opcode.Length && found; k++) found = code[i + k] == opcode[k];
            if (found && code[i + opcode.Length] != 0) return code[i + opcode.Length];
        }
        return 0;
    }

    private static int LaneIndex(int priority) => priority == 2 ? 0 : priority == 0 ? 2 : 1;

    // ---- the hourly tick: its waits may spin longer ----

    /// <summary>
    /// Told of every hourly tick, with the performance counter's readings at its start and at its end: the parts that
    /// time the game's frames hang off this one hook.
    /// </summary>
    internal static Action<long, long>? HourlyTicked { get; set; }

    private static void InstallHourlyTick() =>
        _hourly = Patches.Hook<HourlyTickFn>(Sig.Find(Signatures.HourlyTick), (nint gameState) =>
        {
            var started = Stopwatch.GetTimestamp();
            Volatile.Write(ref _inHourlyTick, 1);
            try { _hourly!.OriginalFunction(gameState); }
            finally { Volatile.Write(ref _inHourlyTick, 0); }
            try { HourlyTicked?.Invoke(started, Stopwatch.GetTimestamp()); }
            catch (Exception e) { _log.Once("the hourly tick's listeners", e); } // must not run the tick again
        });

    // ---- the waits for a task's state ----

    private static void InstallWaits()
    {
        if (!Instructions.HasClock) throw new InvalidOperationException("the time stamp counter cannot be read");
        var wait = Sig.Find(Signatures.TaskWait);
        // CTask::Wait: mov rbx,[rcx+the task's state object] ... movzx eax, byte [rbx+its state].
        _taskStateObject = FieldAfter(wait, [0x48, 0x8B, 0x59], 0x40);
        _taskState = FieldAfter(wait, [0x0F, 0xB6, 0x43], 0x40);
        if (_taskStateObject == 0 || _taskState == 0) throw new InvalidOperationException("CTask::Wait does not show where it reads the task's state");
        _wait = Patches.Hook<TaskWaitFn>(wait, static task => SlowWait(task, Volatile.Read(ref _inHourlyTick) != 0));
        // The hourly tick's own wait: its yield now calls ours, with the task it waits for (in rbx there).
        var site = Sig.Find(Signatures.HourlyWaitYield) + 7;
        _hourlyWaitLabel = Breadcrumb.Label($"Performance hourly wait ({Breadcrumb.Where(site)})");
        _ = Patches.Asm(site, 5, "use64", "mov rcx, rbx", $"mov rax, 0x{(nint)(delegate* unmanaged<nint, void>)&HourlyWait:X}", "call rax");
    }

    // ---- the worker cap ----

    /// <summary>
    /// The worker counts CTaskManager::Init is held to: a number counts from 2 (to 64, low priority 32), 0 asks for the CPU
    /// layout's own, below 0 for none. The main thread keeps a core of its own.
    /// </summary>
    internal static (int Normal, int Low) Caps(int normalSetting, int lowSetting, Cpu.Layout cpu)
    {
        var recommended = Cpu.Recommend(cpu, 64, 32);
        var normal = normalSetting < 0 ? -1
            : normalSetting > 0 ? Math.Clamp(normalSetting, 2, 64)
            : AutomaticNormalCap(cpu);
        var low = lowSetting < 0 ? -1
            : lowSetting > 0 ? Math.Clamp(lowSetting, 2, 32)
            : Math.Max(recommended.Low, 2);
        return (normal, low);
    }

    /// <summary>The normal priority worker count the CPU layout asks for when the setting leaves it open.</summary>
    internal static int AutomaticNormalCap(Cpu.Layout cpu) => cpu.SteamDeck ? Cpu.SafeNormalWorkerCap(cpu) : Math.Max(Cpu.Recommend(cpu, 64, 32).Normal, 2);

    private static void InstallCap()
    {
        if (_cfg.NormalWorkerCap < 0 && _cfg.LowWorkerCap < 0) return;
        _init = Patches.Hook<TaskInitFn>(Sig.Find(Signatures.TaskInit), (manager, name, normal, low) =>
        {
            var (normalCap, lowCap) = Caps(_cfg.NormalWorkerCap, _cfg.LowWorkerCap, _cpu);
            var (wantedNormal, wantedLow) = (normal, low);
            if (normalCap > 0 && normal > normalCap) normal = normalCap;
            if (lowCap > 0 && low > lowCap) low = lowCap;
            FastSlots = Math.Max(Cpu.SafeNormalWorkerCap(_cpu), 2);
            Volatile.Write(ref _clampedNormal, normal);
            _log.Info($"task workers: normal {wantedNormal} -> {normal}, low {wantedLow} -> {low}");
            return _init!.OriginalFunction(manager, name, normal, low);
        });
    }

    // ---- which cores the workers run on ----

    private static void InstallWorkerCores()
    {
        if (_priority == 0) throw new InvalidOperationException("the worker's priority field was not found");
        _create = Patches.Hook<CreateWorkerFn>(Sig.Find(Signatures.CreateWorker), (manager, name, priority, description) =>
        {
            var slot = _create!.OriginalFunction(manager, name, priority, description);
            // Steered from the thread that made the worker, never from the worker itself: a worker's thread must not start in managed code.
            if (slot != 0) Steer(*(nint*)slot, priority);
            return slot;
        });
    }

    private static void Steer(nint worker, int priority)
    {
        var thread = *(nint*)(worker + WorkerThread);
        var handle = thread != 0 ? *(nint*)thread : 0;
        if (priority < 1 || Interlocked.Increment(ref _normalWorkers) > FastSlots)
        {
            // Low priority workers, and the normal ones past the first FastSlots: the slow cores.
            if (handle != 0) { Cpu.SteerHandleToSlowCores(handle); RememberSlowThread(handle); }
        }
        else if (handle != 0) Cpu.SteerHandleToFastCores(handle, true); // the simulation's own: the fast cores, pinned
    }

    // ---- the wake-ups ----

    private static void InstallWakeOne()
    {
        if (_wakeSlot == null) throw new InvalidOperationException("the single wake-up was not found");
        _wake = Patches.Hook<WakeFn>(Sig.Find(Signatures.Wake), (lane, mode) =>
        {
            // Mode 0 wakes the first sleeping worker and, if none sleeps, every one of them: one awake worker gets the hint instead,
            // unless one is already notified.
            if (lane == 0 || mode != 0) _wake!.OriginalFunction(lane, mode);
            else WakeOneWorker(lane);
        });
    }

    private static void InstallWakeN()
    {
        if (_wakeSlot == null) throw new InvalidOperationException("the single wake-up was not found");
        _wakeN = Patches.Hook<WakeNFn>(Sig.Find(Signatures.WakeN), (lane, count) =>
        {
            if (lane == 0 || count <= 0) return;
            var slotCount = Volatile.Read(ref *(int*)(lane + LaneSlotCount));
            var slots = *(byte**)lane;
            if (slotCount <= 0 || slots == null) return;
            WakeBounded(slots, slotCount, WakeCap(count, slotCount, FastSlots, _cascadeActive), _wakeSlot);
        });
    }

    /// <summary>How many workers one wake-up of <paramref name="count"/> may reach: as many as there are fast ones, at least 4, while the cascade is on.</summary>
    internal static int WakeCap(int count, int slots, int fastSlots, bool cascade) =>
        !cascade || count <= 0 || slots <= 0 ? count : Math.Min(count, fastSlots >= 4 ? fastSlots : 4);

    /// <summary>
    /// Wakes up to <paramref name="count"/> of <paramref name="slots"/>: the sleeping ones (state 1) first, then those not
    /// yet notified (state 0). Never more than asked, never all of them by accident.
    /// </summary>
    internal static int WakeBounded(byte* slots, int count, int toWake, delegate* unmanaged<nint, void> wake)
    {
        if (count <= 0 || toWake <= 0) return 0;
        var target = Math.Min(toWake, count);
        var woken = 0;
        for (var i = 0; i < count && woken < target; i++)
            if (Volatile.Read(ref slots[i * SlotSize + SlotState]) == 1) { wake((nint)(slots + i * SlotSize)); woken++; }
        for (var i = 0; i < count && woken < target; i++)
            if (Volatile.Read(ref slots[i * SlotSize + SlotState]) != 2) { wake((nint)(slots + i * SlotSize)); woken++; }
        return woken;
    }

    /// <summary>
    /// Wakes one worker: the first sleeping one; if none sleeps, the first awake one, unless one is already notified.
    /// </summary>
    internal static bool WakeOne(byte* slots, int count, delegate* unmanaged<nint, void> wake)
    {
        var notified = false;
        var firstAwake = -1;
        for (var i = 0; i < count; i++)
        {
            var state = Volatile.Read(ref slots[i * SlotSize + SlotState]);
            if (state == 1) { wake((nint)(slots + i * SlotSize)); return true; }
            if (state == 2) notified = true;
            else if (firstAwake < 0) firstAwake = i;
        }
        if (notified || firstAwake < 0) return false;
        wake((nint)(slots + firstAwake * SlotSize));
        return true;
    }

    /// <summary>
    /// Wakes sleeping workers for the work still queued (<paramref name="remaining"/> items), less those already notified,
    /// and at most two.
    /// </summary>
    internal static int Cascade(byte* slots, int count, int remaining, delegate* unmanaged<nint, void> wake)
    {
        var notified = 0;
        var sleeping = stackalloc nint[2];
        var sleepers = 0;
        for (var i = 0; i < count; i++)
        {
            var state = Volatile.Read(ref slots[i * SlotSize + SlotState]);
            if (state == 2)
            {
                if (++notified >= remaining) return 0;
            }
            else if (state == 1 && sleepers < 2) sleeping[sleepers++] = (nint)(slots + i * SlotSize);
        }
        var needed = remaining - notified;
        if (needed <= 0 || sleepers == 0) return 0;
        var toWake = Math.Min(needed, sleepers);
        for (var i = 0; i < toWake; i++) wake(sleeping[i]);
        return toWake;
    }

    private static void WakeOneWorker(nint lane)
    {
        var count = Volatile.Read(ref *(int*)(lane + LaneSlotCount));
        var slots = *(byte**)lane;
        if (count > 0 && slots != null && _wakeSlot != null) WakeOne(slots, count, _wakeSlot);
    }

    /// <summary>The lane's wake-up with mode 0: ours when the hook is in, else the game's.</summary>
    private static void WakeOneOn(nint lane)
    {
        if (_wake != null) WakeOneWorker(lane);
        else if (_gameWake != null) _gameWake(lane, 0);
    }

    private static bool HasSleepingWorker(nint lane)
    {
        var count = Volatile.Read(ref *(int*)(lane + LaneSlotCount));
        var slots = *(byte**)lane;
        if (count <= 0 || count > 256 || slots == null) return false;
        for (var i = 0; i < count; i++)
            if (Volatile.Read(ref slots[i * SlotSize + SlotState]) == 1) return true;
        return false;
    }

    // ---- the workers' pop ----

    private static void InstallPop()
    {
        if (_priority == 0) throw new InvalidOperationException("the worker's priority field was not found");
        _pop = Patches.Hook<TryPopFn>(Sig.Find(Signatures.TryPop), Pop);
        // The pieces of the fast path: without one of them the hook only adds the look after a sleep.
        Part.Try(_log, "the local queue's pop", () => _localPop = (delegate* unmanaged<nint, nint*, byte>)Sig.Find(Signatures.LocalTryPop));
        Part.Try(_log, "the shared queue's pop", () => _globalPop = (delegate* unmanaged<nint, nint*, byte>)Sig.Find(Signatures.GlobalTryPop));
        Part.Try(_log, "the lane's wake-up", () => _gameWake = (delegate* unmanaged<nint, int, void>)Sig.Find(Signatures.Wake));
        _fastPop = _localPop != null && _globalPop != null && (_gameWake != null || _wake != null);
        _cascadeActive = _cfg.WorkerWakeCascade;
    }

    private static bool HasItems(nint queue) =>
        (uint)Volatile.Read(ref *(int*)queue) - (uint)Volatile.Read(ref *(int*)(queue + QueueTail)) > 0;

    private static int Queued(nint queue)
    {
        var difference = (int)((uint)Volatile.Read(ref *(int*)queue) - (uint)Volatile.Read(ref *(int*)(queue + QueueTail)));
        return difference <= 0 ? 0 : difference > 1024 ? 1024 : difference;
    }

    /// <summary>Pops the worker's own queue, then its lane's, without the game's scout count. True with the task in <paramref name="task"/>.</summary>
    private static bool FastPop(nint local, nint shared, ref nint task)
    {
        nint popped = 0;
        var taken = HasItems(local) && _localPop(local, &popped) != 0;
        if (!taken && shared != 0 && HasItems(shared)) taken = _globalPop(shared, &popped) != 0;
        if (!taken) return false;
        task = popped;
        Stamp();
        return true;
    }

    /// <summary><see cref="FastPop"/>, then the cascade. Once a task is taken it is the worker's: a failure after that is logged, not thrown.</summary>
    private static bool Take(nint local, nint shared, ref nint task, (nint Lane, nint Local, nint Shared, int Priority) lane)
    {
        if (!FastPop(local, shared, ref task)) return false;
        _log.Guard("the cascade wake", lane, static s => CascadeIfMoreWork(s.Lane, s.Local, s.Shared, s.Priority));
        return true;
    }

    /// <summary>
    /// While more work is queued, wakes peers: up to two sleepers for it with the cascade on; else the lane's wake-up, when a
    /// worker sleeps or nobody is out looking for work.
    /// </summary>
    private static void CascadeIfMoreWork(nint lane, nint local, nint shared, int priority)
    {
        var remaining = Queued(local) + (shared != 0 ? Queued(shared) : 0);
        if (remaining <= 0) return;
        var count = Volatile.Read(ref *(int*)(lane + LaneSlotCount));
        if (count <= 1) return;
        var slots = *(byte**)lane;
        if (_cfg.WorkerWakeCascade && _wakeSlot != null)
        {
            if (slots != null) _ = Cascade(slots, count, remaining, _wakeSlot);
            return;
        }
        var scouting = Volatile.Read(ref *(int*)(lane + LaneScouts));
        var holding = SpinFast != 0 || SpinSlow != 0 ? Volatile.Read(ref LaneHolding[LaneIndex(priority) * 16]) : 0;
        if (HasSleepingWorker(lane) || holding <= 0 && scouting <= 0) WakeOneOn(lane);
    }

    /// <summary>The worker's place among the normal priority ones: the normal lane's in slot order, the above normal lane's after them.</summary>
    private static int NormalOrder(nint worker, int priority)
    {
        var index = *(int*)(worker + WorkerIndex);
        return priority == 1 ? index : *(int*)(*(nint*)(worker + WorkerManager) + LaneBase + LaneSize + LaneWorkerCount) + index;
    }

    private static void Stamp()
    {
        var now = Instructions.Now();
        _threadLastWork = now;
        var last = Volatile.Read(ref _lastWork);
        if (now > last && now - last >= (ulong)WorkStampStride) Volatile.Write(ref _lastWork, now);
    }

    /// <summary>Whether the pool took work in the last moments, or the hourly tick is running: the spin hold is for then.</summary>
    private static bool ActiveRecently()
    {
        if (Volatile.Read(ref _inHourlyTick) != 0) return true;
        var now = Instructions.Now();
        var last = Volatile.Read(ref _lastWork);
        var recent = _threadLastWork > last ? _threadLastWork : last;
        return recent != 0 && now >= recent && now - recent < (ulong)RecentWorkWindow;
    }

    // The game calls this on its worker threads for as long as the game runs: nothing here allocates.
    private static byte Pop(nint worker, ref nint outTask)
    {
        var manager = *(nint*)(worker + WorkerManager);
        var priority = *(int*)(worker + _priority);
        if (manager == 0 || (uint)priority > 2) return _pop!.OriginalFunction(worker, ref outTask);
        outTask = 0;
        var lane = manager + LaneBase + LaneIndex(priority) * LaneSize;
        var local = worker + WorkerQueue;
        var header = *(nint*)(lane + LaneGlobalQueue);
        var shared = header != 0 ? header + GlobalQueue : 0;
        var stop = (nint)(worker + WorkerStop);
        var active = (int*)(lane + LaneActive);
        var queues = (Lane: lane, Local: local, Shared: shared, Priority: priority);

        if (_fastPop && Take(local, shared, ref outTask, queues)) return 1;

        // The spin hold: a worker of the fast cores spins for work instead of sleeping, while the pool is busy.
        var slow = SplitWorkers && (priority < 1 || NormalOrder(worker, priority) >= FastSlots);
        var hold = priority >= 1 && !slow ? SpinFast : SpinSlow;
        if (hold > 0 && Volatile.Read(ref *(byte*)stop) != 2 && ActiveRecently()
            && HoldForWork(local, shared, stop, active, false, LaneIndex(priority), Instructions.Now() + (ulong)hold, 20 * (ulong)TicksPerUs, HasWaitpkg, 0)
            && Volatile.Read(ref *(byte*)stop) != 2 && Take(local, shared, ref outTask, queues)) return 1;

        var keep = _pop!.OriginalFunction(worker, ref outTask);
        if (keep == 0) return keep;
        if (outTask != 0)
        {
            Stamp();
            if (_cfg.WorkerWakeCascade) _log.Guard("the cascade wake", queues, static s => CascadeIfMoreWork(s.Lane, s.Local, s.Shared, s.Priority));
            return keep;
        }
        // The game found nothing, maybe after a sleep on the slot: one more look before the worker loops.
        if (Volatile.Read(ref *(byte*)stop) == 2 || Volatile.Read(ref *active) <= 0) return keep;
        if (HasWaitpkg && hold > 0)
        {
            var woke = HoldForWork(local, shared, stop, active, true, LaneIndex(priority), Instructions.Now() + 30 * (ulong)TicksPerUs, 15 * (ulong)TicksPerUs, true, 1);
            if (woke && Volatile.Read(ref *(byte*)stop) != 2 && Take(local, shared, ref outTask, queues)) return 1;
            if (!woke && Volatile.Read(ref *(byte*)stop) != 2) Kernel.SwitchToThread();
        }
        else
            for (var iteration = 0; iteration < ScoutPauses + 8; iteration++)
            {
                if (Volatile.Read(ref *(byte*)stop) == 2) break;
                if (HasItems(local) || shared != 0 && HasItems(shared))
                {
                    if (Take(local, shared, ref outTask, queues)) return 1;
                    break;
                }
                if (Volatile.Read(ref *active) <= 0) break;
                if (iteration < ScoutPauses) Sse.Pause();
                else { Kernel.SwitchToThread(); break; }
            }
        return keep;
    }
}
