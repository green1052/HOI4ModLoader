using System.Runtime.CompilerServices;
using HOI4ModLoader;

[assembly: InternalsVisibleTo("Signatures.Tests")]

namespace Performance;

/// <summary>
/// Makes the game's own code faster by how its task threads are run. It changes when work is done, never what is done: no
/// game rule, and nothing other players see.
/// </summary>
[Plugin("com.green1052.perf", "Performance", "1.0.0", GameVersion = "1.20.2.1", AffectsGameState = false)]
public class Performance : Plugin
{
    public override void Load()
    {
        TaskThreads.Install(new TaskThreads.Settings(
            TaskWaitBackoff: Config.Bind("ThreadPool", "TaskWaitBackoff", true, "Wait for a task with a short spin before giving up the thread."),
            WorkerScoutYield: Config.Bind("ThreadPool", "WorkerScoutYield", true, "Workers pick up queued work sooner, and wake others only while more is queued."),
            WorkerSpinHoldUs: Math.Clamp(Config.Bind("ThreadPool", "WorkerSpinHoldUs", 0, "How long a worker with no work spins for more, in microseconds. 0: off."), 0, 2000),
            NormalWorkerCap: Config.Bind("ThreadPool", "NormalWorkerCap", 0, "Most normal task workers. 0: automatic, -1: no limit."),
            LowWorkerCap: Config.Bind("ThreadPool", "LowWorkerCap", 0, "Most low priority task workers. 0: automatic, -1: no limit."),
            PinHybridCores: Config.Bind("ThreadPool", "PinHybridCores", true, "On a CPU with fast and slow cores, keep the main thread and the first workers on the fast ones."),
            WorkerWakeNFix: Config.Bind("ThreadPool", "WorkerWakeNFix", true, "One wake-up reaches at most as many workers as there are fast ones, and never fewer than 4."),
            WorkerWakeStormFix: Config.Bind("ThreadPool", "WorkerWakeStormFix", true, "Wake one worker at a time instead of all of them."),
            WorkerWakeCascade: Config.Bind("ThreadPool", "WorkerWakeCascade", true, "A worker that takes work wakes up to two more, and only while more is queued."),
            AntiBgThrottle: Config.Bind("ThreadPool", "AntiBgThrottle", true, "Keep Windows from slowing the game down in the background, and give it above normal priority.")), Log);
    }
}
