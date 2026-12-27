using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;

namespace Performance;

/// <summary>The waits for a task's state: the game's own, with a timed spin in front of each yield.</summary>
internal static unsafe partial class TaskThreads
{
    /// <summary>
    /// The hourly tick's wait for its parallel work. The game calls it as a raw function pointer from an assembly hook:
    /// nothing may throw out of here.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void HourlyWait(nint task)
    {
        var crumb = Breadcrumb.Enter(_hourlyWaitLabel);
        try { Hourly(task); }
        catch (Exception e) { _log.Once("the hourly wait", e); }
        finally { Breadcrumb.Leave(crumb); }
    }

    /// <summary>The state byte the task is waited on, or null when the task has none.</summary>
    private static byte* StateOf(nint task)
    {
        var stateObject = *(nint*)(task + _taskStateObject);
        return stateObject == 0 ? null : (byte*)(stateObject + _taskState);
    }

    /// <summary>A task is done when its state is 2 or 3.</summary>
    private static bool Done(byte* state) => (byte)(*state - 2) <= 1;

    private static void Pause()
    {
        Sse.Pause();
        Sse.Pause();
        Sse.Pause();
        Sse.Pause();
    }

    /// <summary>Whether the time stamp counter has passed <paramref name="deadline"/>.</summary>
    private static bool Reached(ulong now, ulong deadline) => (long)(now - deadline) >= 0;

    // Two waits for as long as <paramref name="until"/>, in steps: with the wait instructions, a wait on a memory write
    // of at most a step each time; else pauses. True as soon as the wait is over.

    private static bool HoldForState(byte* state, ulong until, ulong step, bool waitpkg, uint control)
    {
        if (Done(state)) return true;
        if (step < 1000) step = 20000;
        for (;;)
        {
            if (waitpkg)
            {
                Instructions.Watch((nint)state);
                if (Done(state)) return true;
                var now = Instructions.Now();
                if (Reached(now, until)) return Done(state);
                var next = now + step;
                Instructions.Sleep(control, next >= until ? until : next);
            }
            else Pause();
            if (Done(state)) return true;
            if (Reached(Instructions.Now(), until)) return Done(state);
        }
    }

    private static bool HoldForWork(nint local, nint shared, nint stop, int* active, bool alsoWhenIdle, int lane, ulong until, ulong step, bool waitpkg, uint control)
    {
        bool Ready() => HasItems(local) || shared != 0 && HasItems(shared) || Volatile.Read(ref *(byte*)stop) == 2
            || alsoWhenIdle && Volatile.Read(ref *active) <= 0;
        var watch = shared != 0 ? shared : local; // the head of the shared queue, else of the worker's own
        Interlocked.Increment(ref LaneHolding[lane * 16]);
        try
        {
            if (Ready()) return true;
            if (step < 1000) step = 20000;
            for (;;)
            {
                if (waitpkg)
                {
                    Instructions.Watch(watch);
                    if (Ready()) return true;
                    var now = Instructions.Now();
                    if (Reached(now, until)) return Ready();
                    var next = now + step;
                    Instructions.Sleep(control, next >= until ? until : next);
                }
                else Pause();
                if (Ready()) return true;
                if (Reached(Instructions.Now(), until)) return Ready();
            }
        }
        finally { Interlocked.Decrement(ref LaneHolding[lane * 16]); }
    }

    /// <summary>
    /// CTask::Wait: first a short wait on the task's state (longer during the hourly tick), then yields with waits between
    /// them, then plain waits on the state. The game's own loop only yields.
    /// </summary>
    internal static void SlowWait(nint task, bool hourlyTick)
    {
        var state = task == 0 ? null : StateOf(task);
        if (state == null || Done(state)) return;
        var perUs = (ulong)(TicksPerUs is >= 500 and <= 20000 ? TicksPerUs : 3500);
        var from = Instructions.Now();
        var firstPhase = from + (ulong)(hourlyTick ? 120 : 32) * perUs;
        var secondPhase = from + (ulong)(hourlyTick ? 400 : 96) * perUs;
        var quarter = 25 * perUs;
        if (HoldForState(state, firstPhase, quarter, HasWaitpkg, 1)) return;
        while (!Done(state))
        {
            Kernel.SwitchToThread();
            if (Done(state)) return;
            var now = Instructions.Now();
            if (Reached(now, secondPhase)) break;
            if (HasWaitpkg)
            {
                Instructions.Watch((nint)state);
                if (Done(state)) return;
                var next = now + quarter;
                Instructions.Sleep(1, next >= secondPhase ? secondPhase : next);
            }
            else
                for (var i = 0; i < 16; i++)
                {
                    Sse.Pause();
                    if (Done(state)) return;
                }
        }
        for (uint rounds = 0; !Done(state);)
        {
            if (!HasWaitpkg) { Kernel.SwitchToThread(); continue; }
            Instructions.Watch((nint)state);
            if (Done(state)) return;
            Instructions.Sleep(0, Instructions.Now() + 100 * perUs);
            if (Done(state)) return;
            if ((++rounds & 3) == 0) Kernel.SwitchToThread();
        }
    }

    /// <summary>The hourly tick's wait: as short a one as gets the task done, then one yield as the game's own does.</summary>
    private static void Hourly(nint task)
    {
        if (task == 0) { Kernel.SwitchToThread(); return; }
        var state = StateOf(task);
        if (state == null || Done(state)) return;
        var now = Instructions.Now();
        var perUs = (ulong)TicksPerUs;
        var done = HasWaitpkg
            ? HoldForState(state, now + 100 * perUs, 25 * perUs, true, 1) || HoldForState(state, now + 400 * perUs, 75 * perUs, true, 0)
            : HoldForState(state, now + 64 * perUs, 16 * perUs, false, 1);
        if (!done) Kernel.SwitchToThread();
    }
}
