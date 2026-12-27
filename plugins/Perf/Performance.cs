using System.Runtime.CompilerServices;
using HOI4ModLoader;

[assembly: InternalsVisibleTo("Signatures.Tests")]

namespace Performance;

/// <summary>
/// Makes the game's own code faster: how its task threads are run, how its parallel loops are shared out, and how few
/// frames it can draw. It changes when work is done, never what is done: no game rule, and nothing other players see.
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
        // The plan needs the task threads' layout, so it comes after them.
        ParallelFor.Install(Config.Bind("ThreadPool", "LptStaticShadowSteal", true, "Each worker first works through its planned share of a parallel loop, then takes what the others left."), Log);

        var frames = new Frames();
        frames.Install(new Frames.Settings(
            Speed5Decouple: Config.Bind("Frames", "Speed5Decouple", true, "At speed 5 draw fewer frames, so the simulation gets more of the time."),
            Speed5RenderMs: Math.Clamp(Config.Bind("Frames", "Speed5RenderMs", 16, "Milliseconds between two frames at speed 5. Up to 16 draws every frame; 125 at most."), 0, 1000),
            IdleGraceMs: Math.Clamp(Config.Bind("Frames", "IdleGraceMs", 200, "Milliseconds without input before a frame may be dropped at speed 5. 0: at once."), 0, 60_000),
            BackgroundRenderMs: Math.Clamp(Config.Bind("Frames", "BackgroundRenderMs", 350, "Milliseconds between two frames while the game is in the background. 0: every frame."), 0, 60_000),
            StartupNoVsync: Config.Bind("Frames", "StartupNoVsync", true, "No vertical sync while loading and at speed 5."),
            MenuFpsCap: Math.Clamp(Config.Bind("Frames", "MenuFpsCap", 60, "Frames per second in the main menu when vertical sync is off. 0: uncapped."), 0, 1000)), Log);

        MapRender.Install(Log, Config.Bind("Map", "FrustumCullSimd", true, "Checks four camera planes at a time when deciding what of the map to draw."), Config.Bind("Map", "ParallelRenderSort", true, "Sorts what the map draws with a faster sort, on several threads for long lists."));

        StartupCaches.Install(new(ShaderDiskCache: Config.Bind("Loading", "ShaderDiskCache", true, "Keep what the shader compiler made, so that a shader seen before is not compiled again."), ShaderLookupCache: Config.Bind("Loading", "ShaderLookupCache", true, "While loading, a shader asked for again is found instead of loaded again."), TextureNegativeCache: Config.Bind("Loading", "TextureNegativeCache", true, "While loading, a texture file that is not there is not searched for again.")), Log);
    }
}
