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

        SaveSpool.Install(new SaveSpool.Settings(Config.Bind("Saving", "AsyncSaveSpool", true, "Save games are written in the background, so the game does not wait for the disk.")), Log, frames.TransferRecentlyActive);

        new TransferWindow().Install(new TransferWindow.Settings(
            Enabled: Config.Bind("MpTransfer", "Accelerated", true, "A save sent to a joining player goes with more chunks in flight at once, so the transfer is shorter."),
            MaxInFlight: Config.Bind("MpTransfer", "MaxInFlightChunks", 48, "Chunks of a transfer in flight at most. 8 to 128."),
            InitialInFlight: Config.Bind("MpTransfer", "InitialInFlightChunks", 32, "Chunks of a transfer in flight before any was acknowledged. 8 to the most."),
            ImmediateAckRefill: Config.Bind("MpTransfer", "ImmediateAckRefill", true, "More chunks go out as soon as one was acknowledged, not on the next frame."),
            Pacing: Config.Bind("MpTransfer", "Pacing", true, "Chunks go out evenly instead of in bursts."),
            RetransmitTimeoutSec: Config.Bind("MpTransfer", "RetransmitTimeoutSec", 10, "Seconds without an acknowledgement before chunks are sent again. At least 2.")), Log, frames.TransferActive);

        if (Config.Bind("Sim", "FlagIndex", true, "Looks a flag up in an index of its container instead of walking the container from the start."))
            new FlagIndex().Install(Log);
        if (Config.Bind("Sim", "OpenListQueue", true, "Moves the pathfinder's open list on without a division at each step."))
            new OpenListQueue().Install(Log);
        if (Config.Bind("Sim", "EquipStockpile", true, "Reads a country's equipment stockpile two entries at a time when asked what is in it."))
            new EquipStockpile().Install(Log);
        if (Config.Bind("Sim", "HeapSift", true, "Moves a heap's entries up over the one sifting down once, instead of swapping it down level by level."))
            new HeapSift().Install(Log);

        // The compiled triggers and formulas read the game's code: they come last; the triggers watch the game world from the frames.
        if (Config.Bind("Sim", "TriggerJit", true, "Evaluates and, nor and or triggers that are met often with generated code, looking their simple parts up without a call."))
        {
            TriggerJit.Install(Log);
            frames.Watched = TriggerJit.Poll;
        }
        if (Config.Bind("Sim", "FormulaJit", true, "Evaluates scripted value formulas that are met often with generated code, folding their constant multipliers and addends into it."))
            FormulaJit.Install(Log);
        // The idea scan hooks the evaluation the compiled triggers' layout is read from: it comes after them, and watches the game world from the frames too.
        if (Config.Bind("Sim", "IdeaScan", true, "Looks for the idea a has_idea trigger names in the country's ideas four at a time."))
        {
            IdeaScan.Install(Log);
            frames.Watched += IdeaScan.Poll;
        }
        // The hashed strings' index reads the same layout of the game: it comes last, and watches the game world from the frames too.
        if (Config.Bind("Sim", "HashedStrings", true, "Looks a hashed string up in an index of its table, kept on the thread that asks, instead of walking the table from the start."))
        {
            new HashedStrings().Install(Log);
            frames.Watched += HashedStrings.Poll;
        }
        // The motorization reads the same layout for a tag's country.
        new SupplyMath().Install(Log, Config.Bind("Sim", "SupplySeries", true, "Adds up a supply score's falling steps at once instead of 100000 of the amount at a time."),
            Config.Bind("Sim", "SupplyMotorization", true, "Looks for a country's motorization four entries at a time instead of twice one by one."));
        // The leaves take the compiled triggers' layout for the game state: they come after them.
        if (Config.Bind("Sim", "LeafBypass", true, "Answers four small asks of the game without the checks around them: a tag's index and country, a cached trade influence and a supply entry."))
            new LeafBypass().Install(Log);
        if (Config.Bind("Sim", "ControllerMatch", true, "Says whether a state's owner is in a sorted list of controllers, and whether two tags name one country, without the checks around them."))
            new ControllerMatch().Install(Log);
        if (Config.Bind("Sim", "FlipDir", true, "Turns the direction across a border around without the check around it."))
            new FlipDir().Install(Log);
        // The blocking order takes the same layout for the order's country.
        if (Config.Bind("Sim", "BlockingOrder", true, "Says whether a unit's orders block it without the checks around the country lookup."))
            new BlockingOrder().Install(Log);
        if (Config.Bind("Sim", "AirBaseCount", true, "Adds up the planes in a country's air bases in one pass instead of asking each wing group."))
            new AirBaseCount().Install(Log);
        // The state's values take the compiled triggers' layout for a tag's index.
        if (Config.Bind("Sim", "StateValues", true, "Finds a tag's modifier value and a resource's base amount in a state without the game's calls."))
            new StateValues().Install(Log);
        if (Config.Bind("Sim", "ActiveResource", true, "Says whether a state has an active resource item without the game's calls."))
            new ActiveResource().Install(Log);
        if (Config.Bind("Sim", "BuildingHealth", true, "Works a building's health out without the game's division instruction."))
            new BuildingHealth().Install(Log);
    }
}
