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
        // The body contracts come first: every lookup from here on is held to them.
        BodyContracts.Install(Math.Clamp(Config.Bind("General", "BodyContractMode", 1, "A hook stays off when the code of its function is not as it was in 1.20.2.1. 0: off, 1: field offsets only, 2: the code too."), 0, 2));
        // The benchmark times the run from here; it listens to the hourly ticks once everything else does.
        var bench = new Bench($"{Info.Name} v{Info.Version}", Loader.ModsDir,
            Config.Bind("General", "LogBench", true, "Writes a line per simulated day to bench_days.csv, and a summary to bench_summary.txt when the game leaves."),
            Math.Clamp(Config.Bind("General", "AutoExitHours", 0, "Simulated hours before the game leaves by itself. 0: never."), 0, int.MaxValue));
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
        if (Config.Bind("ThreadPool", "WorkerFpuState", true, "Every task worker starts with its FPU set to round to nearest with all exceptions masked."))
            WorkerFpu.Install(Log);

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
        // The file table keeps the loading caches' tick listener: it is let go of at the same first tick.
        VfsCache.Install(new(Cache: Config.Bind("Loading", "StartupVfsCache", true, "While loading, a file's attributes are answered from one listing of its folder instead of the disk."),
            SeqReadHint: Config.Bind("Loading", "StartupSeqReadHint", true, "While loading, a file opened for reading gets Windows' read-ahead hint, and one known to be missing is not opened."),
            FindFirstAccel: Config.Bind("Loading", "StartupFindFirstAccel", true, "While loading, a folder listing known to be of a missing folder fails at once, and the others are read with fewer Windows calls.")), Log);

        SaveSpool.Install(new SaveSpool.Settings(Config.Bind("Saving", "AsyncSaveSpool", true, "Save games are written in the background, so the game does not wait for the disk.")), Log, frames.TransferRecentlyActive);
        // The read buffer hooks the save spool's buffer size after it, so a save held in memory is still recognised.
        if (Config.Bind("Loading", "PhysfsAdaptiveBuffer", true, "A file opened for reading gets no larger a buffer than the file itself."))
            AdaptiveBuffer.Install(Log);
        if (Config.Bind("Loading", "BufferedFileLogger", true, "The game's log file is written through a 64 KB buffer and flushed at most every 300 milliseconds."))
            BufferedLogger.Install(Log);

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
        if (Config.Bind("Sim", "OrderGroupSeqlock", true, "Reads an order's root group and parent group without their lock while nobody writes them."))
            new OrderRoot().Install(Log);
        if (Config.Bind("Sim", "OrderOwner", true, "Finds the group that owns an order by comparing each group's orders with it two at a time instead of one by one."))
            new OrderOwner().Install(Log);
        if (Config.Bind("Sim", "TokenStringSeqlock", true, "Reads a lexer token's string from the table without its lock while nobody grows the table."))
            new TokenString().Install(Log);
        if (Config.Bind("Sim", "FixedSqrtMemo", true, "Remembers the fixed-point square root of an input on the thread that asked, so that it is not worked out again."))
        {
            var sqrt = new SqrtMemo();
            sqrt.Install(Log);
            // The wrapper takes its roots from the memo.
            if (Config.Bind("Sim", "FixedSqrtWrap", true, "Works a fixed-point square root over the game's whole range out from the memoised root, as the game's wrapper does."))
                new FixedSqrtWrap().Install(Log, sqrt);
        }
        if (Config.Bind("Sim", "GuiCleanupShield", true, "Passes over what is not there when the GUI sweeps its widgets marked for deletion, instead of following it."))
            new GuiCleanup().Install(Log);
        if (Config.Bind("Sim", "OverlayGather", true, "Gathers the overlay widgets of a window's objects in one pass that reads ahead, instead of one object at a time."))
            new OverlayGather().Install(Log);
        if (Config.Bind("Sim", "StatAccumulation", true, "Adds a unit's statistics four shares at a time, passing over the groups that are all zero."))
            new StatAccumulation().Install(Log);
        if (Config.Bind("Sim", "FastFill", true, "Fills the supply's 0xFFFF words a byte at a time with one rep stosb."))
            new FastFill().Install(Log);
        // The worker lambdas' shares: none of them is one of the parallel-for plan's sites.
        new SupplyBatch().Install(Log, Config.Bind("Sim", "SupplyLambdaBatch", true, "The supply update's seven worker lambdas take a larger share of their loop at a time, so they take from its shared cursor less often."),
            Config.Bind("Sim", "UnitLambdaBatch", true, "The lambdas over an army's members and the strategic air wings take a larger share of their loop at a time."));
        if (Config.Bind("Sim", "SupplySearch", true, "Runs the supply search over a table of hubs and naval routes grouped by sea region, with the game's own results."))
        {
            var witness = Config.Bind("Sim", "SupplyWitness", true, "Writes a country's last supply search out again when everything that search read is still the same.") ? new SupplyWitness() : null;
            witness?.Install(Log);
            new SupplySearch().Install(Log, witness);
        }
        if (Config.Bind("Sim", "TradeCoalescer", true, "A loop of offsite building effects updates each state's trade once at its end, not after every level."))
            new TradeCoalescer().Install(Log);
        // The state trade sync takes the compiled triggers' layout for the game state and the tag table.
        new StateTradeSync().Install(Log, Config.Bind("Sim", "StateTradeHashSync", true, "Finds a state among a country's trade items through a hash table instead of a scan over them all for every state."),
            Config.Bind("Sim", "StateTradeOpt", true, "Keeps the states of a country's trade items on the thread, so one already there is known at once and its eligibility not asked."));
        if (Config.Bind("Sim", "VariableMapLookup", true, "Finds a variable in a variable map, asks whether it is there and reads it with one probe of the map's buckets instead of the game's walk."))
            VarMap.Install(Log);
        if (Config.Bind("Sim", "VariableMapWrite", true, "Finds the place a variable goes into in a variable map with one probe of the map's buckets when it is there, and lets the game insert only what is missing."))
            VarMap.InstallWrites(Log);
        if (Config.Bind("Sim", "VariableMapClear", true, "Clears a variable map's names where they are and frees their buffers through the game's allocator, without the game's call for each."))
            VarMap.InstallClear(Log);
        if (Config.Bind("Sim", "TargetedDecisions", true, "The targeted decisions are not gone through again when nothing is queued for them."))
            new TargetedDecisions().Install(Log);
        new TreeClear().Install(Log, Config.Bind("Sim", "TreeClear", true, "Clears a tree of its nodes one by one down its left branches, instead of by recursion."),
            Config.Bind("Sim", "TreeEmptyFast", true, "Clearing a tree that is already empty returns at once."));
        if (Config.Bind("Sim", "SoundFade", true, "A fading sound reads and sets its fade flag without a call, and asks for its play time only when it may end."))
            new SoundFade().Install(Log);
        if (Config.Bind("Sim", "ArrayInsert", true, "Moves the tail of an array aside at once when an 8-byte pair is inserted, instead of swapping it along pair by pair."))
            new ArrayInsert().Install(Log);
        if (Config.Bind("Sim", "SparseRemove", true, "Takes a set out of the arrays that hold it in one step through their index, instead of walking each array."))
            new SparseRemove().Install(Log);
        if (Config.Bind("Sim", "HashAccel", true, "Hashes data faster: four MurmurHash3 blocks at a time, and MD5's block words read at once."))
            new HashAccel().Install(Log);
        if (Config.Bind("Sim", "ScopeTreeClear", true, "Clears a scope tree's children without a hard delete from here, an empty one at once."))
            new ScopeTreeClear().Install(Log);
        if (Config.Bind("Sim", "Rh160Emplace", true, "Finds a key that is already in a 160-byte Robin-Hood map without the game's walk to the insert."))
            new Rh160Emplace().Install(Log);
        if (Config.Bind("Sim", "ObjectByIdCache", true, "Remembers where an object was found by its id the time before, on the thread that asks, and looks there first."))
            new ObjectById().Install(Log);
        if (Config.Bind("Sim", "GsFindInt32Arr", true, "Reads the game state's int array eight at a time when asked where a value is in it."))
            new Int32ArrayFind().Install(Log);
        if (Config.Bind("Sim", "Pair64Find", true, "Finds a pair of words in a Robin-Hood map of 24-byte buckets by one walk of its buckets."))
            new Pair64Find().Install(Log);
        if (Config.Bind("Sim", "CountrySlotClear", true, "Clears a country slot's eight bytes with the tag's index read from the tag table directly."))
            new CountrySlotClear().Install(Log);
        if (Config.Bind("Sim", "CiRobinHood", true, "Finds a string without regard to case in a Robin-Hood map of strings with its own hash and compare."))
            new CiRobinHood().Install(Log);
        if (Config.Bind("Sim", "RefPtrFastReturn", true, "Two reference-pointer getters return their pointer at once while the debug assert flag is off."))
            RefPtrFast.Install(Log);
        if (Config.Bind("Sim", "PairPreFilter", true, "Checks a border pair's distance before the start-up's known-pair lookup, and skips the lookup for a pair too far."))
            PairPreFilter.Install(Log);
        if (Config.Bind("Sim", "WorkerFrustum", true, "Tests a province's four corners against a camera plane with one vector sum per corner instead of three scalar ones."))
            WorkerFrustum.Install(Log);
        if (Config.Bind("Sim", "PtrArrayRemove", true, "Finds the first copy of a pointer in a pointer array two at a time when it is removed from the array."))
            new PtrArrayRemove().Install(Log);
        if (Config.Bind("Sim", "TwoDObjectDelete", true, "Deletes a 2D object with the manager's list searched two at a time, re-read after the unregistering as the game does."))
            new TwoDObjectDelete().Install(Log);
        if (Config.Bind("Sim", "LockedPtrRemove", true, "Swaps every copy of a pointer out of a locked pointer array from the first place holding it, found two at a time."))
            new LockedPtrRemove().Install(Log);
        if (Config.Bind("Sim", "RelationStateScan", true, "Tells whether any country has the relation state 2 with one, reading each country's index from the tag table directly."))
            new RelationStateScan().Install(Log);
        if (Config.Bind("Sim", "ProvinceEdgeTarget", true, "Gives the province an edge of a province leads to without the game's checks around the two reads."))
            new ProvinceEdgeTarget().Install(Log);
        if (Config.Bind("Sim", "SortedEntryFind", true, "Finds an 8-byte key in a sorted array of 12-byte entries by stepping through entries instead of dividing the byte length."))
            new SortedEntryFind().Install(Log);
        if (Config.Bind("Sim", "TwoDTreeTransform", true, "Puts every widget of a 2D tree on its parent's place and alpha from a stack of frames instead of by recursion."))
            new TwoDTreeTransform().Install(Log);
        if (Config.Bind("Sim", "SortItem16", true, "Sorts 16-byte items stably, by insertion up to 32 of them and by a merge sort beyond."))
            new SortItem16().Install(Log);
        if (Config.Bind("Sim", "FillU16", true, "Fills a range of 16-bit words 32 at a time, or a byte at a time when both bytes of the value are the same."))
            new FillU16().Install(Log);
        if (Config.Bind("Sim", "RingBufAccum64", true, "Adds a ring buffer's rows into an array of 64-bit words without a division at every row."))
            new RingBufAccum64().Install(Log);
        if (Config.Bind("Sim", "GaussMulLeaf", true, "Scales a supply value by the falling series of -100000, remembered on the thread while its three constants stand."))
            new GaussMulLeaf().Install(Log);
        if (Config.Bind("Sim", "CrtMemcmp", true, "Compares memory 16 bytes at a time instead of the CRT's 8, in code put over the game's memcmp."))
            CrtMemcmp.Install(Log);
        if (Config.Bind("Sim", "CountryTagMatch", true, "Finds a target's entry for a country without making a scope for every entry's tag, and asks for the next entry's tag ahead."))
            new CountryTagMatch().Install(Log);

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
        // The trade relation and the overlords' chains take the compiled triggers' layout too: they come after them.
        if (Config.Bind("Sim", "TradeRelation", true, "Reads whether two countries can trade from their relation directly, the cheap asks first."))
            new TradeRelation().Install(Log);
        if (Config.Bind("Sim", "OverlordChain", true, "Walks the overlords' chains of two countries from the stack instead of a list on the heap."))
            new OverlordChain().Install(Log);
        // The hashed strings' index reads the same layout of the game: it comes last, and watches the game world from the frames too.
        if (Config.Bind("Sim", "HashedStrings", true, "Looks a hashed string up in an index of its table, kept on the thread that asks, instead of walking the table from the start."))
        {
            new HashedStrings().Install(Log);
            frames.Watched += HashedStrings.Poll;
        }
        // The motorization reads the same layout for a tag's country.
        new SupplyMath().Install(Log, Config.Bind("Sim", "SupplySeries", true, "Adds up a supply score's falling steps at once instead of 100000 of the amount at a time."),
            Config.Bind("Sim", "SupplyMotorization", true, "Looks for a country's motorization four entries at a time instead of twice one by one."),
            Config.Bind("Sim", "SupplyScore", true, "Works a supply score out in one go: its nodes' values summed, the falling series, the days and the bonus."));
        // The supply memo takes the compiled triggers' layout for the game state and the tag table; its thread-kept part is opened around a country's non-local routes.
        if (Config.Bind("Sim", "SupplyMemo", true, "Reads a province's supply distance from its memo without changing the map, and keeps it on the thread during a country's non-local routes."))
        {
            var memo = new SupplyMemo();
            memo.Install(Log);
            memo.OpenRoutes(Log);
            // The province's nodes call the memo's lookup for a province without a value: they need its hook.
            if (Config.Bind("Sim", "SupplyProvNodes", true, "Collects a province's supply nodes with each node's distance read from the thread's memo or the map first, and the lookup only for a province without a value."))
                new SupplyProvCollect().Install(Log, memo);
        }
        // The units' weight takes the compiled triggers' layout for the game state and the tag table.
        if (Config.Bind("Sim", "SupplyUnitWeight", true, "Weighs a province's units for the supply update with each unit's country read once from the tag table, not asked of the game twice."))
            new SupplyUnitWeight().Install(Log);
        if (Config.Bind("Sim", "SupplyDistanceDivision", true, "Divides a supply node's share of its distance without the game's division instruction, and not at all for a province list's last pair, whose share is not used."))
            new SupplyDistance().Install(Log);
        if (Config.Bind("Sim", "SupplyNodeSort", true, "Sorts a supply node's records and entries stably with each record's country read once from the tag table, not asked of the game for every comparison."))
            new SupplyNodeSort().Install(Log);
        if (Config.Bind("Sim", "NavalSupplyAdj", true, "Decides whether supply may cross an adjacency without the log scope the game opens for every ask."))
            new NavalSupplyAdj().Install(Log);
        // The supply maps' insertion: what the supply search, its witness and the memo call.
        if (Config.Bind("Sim", "SupplyHelpers", true, "Puts a new entry into a supply map, or onto the end of a supply list, without the game's further work when its place is free."))
            new SupplyMap().Install(Log);
        if (Config.Bind("Sim", "SupplyListResize", true, "Fills the added entries of a supply list made longer all at once."))
            new SupplyArray().Install(Log);
        // The reset goes through the lists' resize as the game calls it, hooked or not.
        if (Config.Bind("Sim", "SupplyReset", true, "Resets the supply system's sparse maps and an update's work arrays through the game's own functions, without the checks it makes around every step."))
            new SupplyReset().Install(Log);
        if (Config.Bind("Sim", "SupplyMaxValue", true, "Finds a province list's greatest supply node value with the node table read once, not for every province."))
            new SupplyMaxValue().Install(Log);
        // The supply shares take the compiled triggers' layout for the game state and the tag table.
        if (Config.Bind("Sim", "SupplyCountryRatio", true, "Works a supply node's shares to the countries consuming from it out without the game's division instruction, finding each country's entry without a call per comparison."))
            new SupplyCountryRatio().Install(Log);
        // The motorization need takes the same layout.
        if (Config.Bind("Sim", "SupplyMotorSearch", true, "Works a supply node's motorization need out with a search over its records that compares both keys at once, and each country read from the tag table instead of asked of the game."))
            new SupplyMotorSearch().Install(Log);
        if (Config.Bind("Sim", "AddToModifier", true, "Adds a country's dynamic modifiers to its modifier without building a tooltip text for each when none is shown."))
            new AddToModifier().Install(Log);
        // The technology sharing groups take the compiled triggers' layout for the game state.
        if (Config.Bind("Sim", "TechSharing", true, "Counts a technology sharing group's researched members by walking the game's tables instead of asking the game for each."))
            new TechSharing().Install(Log);
        // The diplomacy's fast answers take the compiled triggers' layout for the game state and the country lookup.
        if (Config.Bind("Sim", "Diplomacy", true, "Looks for a special relation through the tag table directly, and says no at once to access and war goal questions whose lists are empty."))
            new Diplomacy().Install(Log);
        // The variables' names take the compiled triggers' layout for the game state and the tag manager.
        if (Config.Bind("Sim", "VariableNames", true, "Builds a variable's name, its prefix and its index included, in one string on the stack instead of five."))
            new VariableName().Install(Log);
        // The scripted values' evaluation takes the same layout for the game state and the tag manager: it comes after the names.
        if (Config.Bind("Sim", "ScriptConstFastPath", true, "Answers a scripted value that is a constant, a formula without nodes or a variable without the game's own evaluation, looking a variable up with one probe."))
        {
            new ScriptValue().Install(Log);
            // The remembered names watch the game world from the frames: another one loaded drops what was remembered.
            if (Config.Bind("Sim", "ScriptValueMicro", true, "Finds a scripted value's variable through the hash of its name, remembered, and the dynamic names it is not in, remembered too."))
            {
                ScriptValueMicro.Install(Log);
                frames.Watched += ScriptValueMicro.Poll;
            }
        }
        // The bundle takes the compiled triggers' layout for the slot of the game state.
        if (Config.Bind("Sim", "IsInArray", true, "Asks whether an array variable holds a value by looking each element's name up directly, instead of asking the game for each."))
            new IsInArray().Install(Log);
        if (Config.Bind("Sim", "StackVariables", true, "Gets, creates and clears a variable by its name built once on the stack and the map's own insert or erase, instead of the game's string per part."))
            new StackVariables().Install(Log);
        // The inline resolution of a scope's variable map takes the triggers' layout for the game state's tables.
        if (Config.Bind("Sim", "VariableMapInline", true, "Finds a scripted value's variable map in the scope from the value's own fields and the game state's tables, without the game's resolution."))
            VariableMapInline.Install(Log);
        if (Config.Bind("Sim", "TempVariableMap", true, "Takes the thread's temporary variable map without the game's assert paths, clearing it only when it holds anything."))
            new TempVariableMap().Install(Log);
        // The triggers' evaluation under the map's guard takes the triggers' layout for the flags and the thread storage's slot; it comes after the formulas, whose guard it uses.
        if (Config.Bind("Sim", "TriggerGuard", true, "Evaluates a trigger under the temporary variable map's guard without the game's scope check and guard calls."))
            new TriggerGuard().Install(Log);
        if (Config.Bind("Sim", "ScopeGuard", true, "Makes and drops the temporary variable map's guard without the game's calls when the map is taken already or only released."))
            new ScopeGuard().Install(Log);
        if (Config.Bind("Sim", "StringHashCache", true, "Finds a hashed string in its hash map by the hash of its key remembered on the thread, instead of the game's hash and walk."))
            new StringHashMap().Install(Log);
        if (Config.Bind("Sim", "TheatreBundle", true, "Runs an event fired at once, a chosen event option and a peace conference's handovers of provinces in the game's theatre bundle, so its theatres are rebuilt once."))
            new TheatreBatch().Install(Log);
        // The enemies' areas' rebuild is kept by the bundle's closures too: it comes right after the bundle, and takes the same layout.
        if (Config.Bind("Sim", "EnemiesAreas", true, "A peace conference's handovers of provinces rebuild the enemies' areas once at their end, not after each province."))
            new TheatreBatch().InstallAreas(Log);
        // The effects' execution takes the compiled triggers' layout for the guard, the profiler's flag and the thread's storage index.
        if (Config.Bind("Sim", "EffectChain", true, "Runs an effect's usual scope checks inline and a list of effects straight through, skipping the profile region and the scope check's call."))
            new EffectChain().Install(Log);
        // The pathfinders read the same layout for the game state, and watch the game world from the frames and the ticks.
        new Pathfind().Install(Log, frames, Config.Bind("Sim", "NavalAStar", true, "Searches a fleet's way over the sea with what the thread keeps from the last search."),
            Config.Bind("Sim", "StateAStar", true, "Searches a way from state to state with what the thread keeps from the last search."),
            Config.Bind("Sim", "NavalPathOpt", true, "Refuses a fleet's way at once when its waters do not touch, its goal cannot be entered or nothing lies before the goal."),
            Config.Bind("Sim", "NavalPathMemo", true, "Takes a fleet's way found this hour again while its ports are there, and refuses a goal in a region the start's cannot reach."),
            Config.Bind("Sim", "StatePathOpt", true, "Refuses a way from state to state at once when the start lies on other land than the goal's, and makes the game's passes check itself."));
        if (Config.Bind("Sim", "NavalSpotting", true, "Skips a naval mission's hourly spotting while its kind has none to spot."))
            new NavalSpotting().Install(Log);
        if (Config.Bind("Sim", "TaskForceWeather", true, "Skips a task force's second modifier lookup when the first one is zero."))
            new TaskForceWeather().Install(Log);
        if (Config.Bind("Sim", "AttritionDraws", true, "Works an army's attrition out with a random draw only where it can change what is lost."))
            new AttritionLoss().Install(Log);
        if (Config.Bind("Sim", "Reinforcement", true, "Runs a unit's hourly reinforcement without the game's checks, and skips its manpower step while nothing is missing."))
            new Reinforcement().Install(Log);
        if (Config.Bind("Sim", "AreaRebuild", true, "Looks a province up in an area two at a time, matches new areas' entries to the existing ones through an index, and finds a shared pair through one."))
            new AreaRebuild().Install(Log);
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
        if (Config.Bind("Sim", "SubUnitMatch", true, "Says whether a unit type is in a list of unit types by comparing four entries at a time and asking for the type's categories once."))
            new SubUnitMatch().Install(Log);
        if (Config.Bind("Sim", "AirBaseUpdate", true, "Works an air base's weighted planes and supply out in one pass over its wings instead of two calls per wing group."))
            new AirBaseUpdate().Install(Log);
        if (Config.Bind("Sim", "AirBaseMetric", true, "Reads an air base widget's two flags directly instead of through two calls when its metric is asked."))
            new AirBaseMetric().Install(Log);
        if (Config.Bind("Sim", "AirScore", true, "Works a country's air score out from its air bases' wings without the game's calls; a tooltip is left to the game."))
            new AirScore().Install(Log);
        if (Config.Bind("Sim", "AirWingFlagSum", true, "Sums the planes of a country's wing groups whose definition has a flag without the game's calls."))
            new AirWingFlagSum().Install(Log);
        if (Config.Bind("Sim", "StrategicAirInvert", true, "Turns the strategic air's hourly loops around: a chunk of countries against each region's wings at once, with the same results."))
            new StrategicAirInvert().Install(Log);
        if (Config.Bind("Sim", "WeatherMath", true, "Works the weather's hourly value out without the game's division instruction; with the weather log on, the game's own pass runs."))
            new WeatherMath().Install(Log);
        // The state's values take the compiled triggers' layout for a tag's index.
        if (Config.Bind("Sim", "StateValues", true, "Finds a tag's modifier value and a resource's base amount in a state without the game's calls."))
            new StateValues().Install(Log);
        if (Config.Bind("Sim", "ActiveResource", true, "Says whether a state has an active resource item without the game's calls."))
            new ActiveResource().Install(Log);
        if (Config.Bind("Sim", "StateResourceOutput", true, "Works a state's resource output out from its arrays and the game static's slot without the game's calls."))
            new StateResourceOutput().Install(Log);
        if (Config.Bind("Sim", "StateResourceAmount", true, "Works how much of a resource a state produces and may export out without the game's calls."))
            new StateResourceAmount().Install(Log);
        if (Config.Bind("Sim", "ResourceOverride", true, "Finds a building's override of a resource's value without the game's copies, and works a country's resources out in one pass."))
            new ResourceOverride().Install(Log);
        if (Config.Bind("Sim", "BuildingHealth", true, "Works a building's health out without the game's division instruction."))
            new BuildingHealth().Install(Log);
        // The modifier's shadow takes the same layout for the game state, and watches the game world from the frames too.
        if (Config.Bind("Sim", "ModifierShadow", true, "Finds a modifier's value through a shadow of a country's modifier and what is remembered of its definitions, instead of the game's search."))
            new ModifierShadow().Install(Log, frames);
        // The scan reads what the shadow remembers of the definitions: it comes after it.
        if (Config.Bind("Sim", "UnitSupplyScan", true, "Finds the army's unit that needs supply through what is remembered of the modifier definitions, without the game's call per unit."))
            new UnitSupplyScan().Install(Log);
        BodyContracts.Report(Log);
        bench.Install();
    }
}
