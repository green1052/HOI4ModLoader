using System.Numerics;
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HOI4ModLoader;

internal static unsafe partial class Perf
{
    /// <summary>
    /// The game's task system: one worker per core and on its own cpu, work cut to fit
    /// them, and workers that wake without a kernel wait. The CPU layout says which cpus the threads take.
    /// </summary>
    internal static partial class Threads
    {
        private const int MaxCpus = 64; // one processor group
        private const int RelationProcessorCore = 0, RelationCache = 2;

        // ---- the layout ----
        private static byte[] _workers = []; // the workers' cpus, in the order they are handed out
        private static int _mainCpu = MaxCpus, _recommended, _pinned;

        // ---- the hooks. The game calls their detours as raw function pointers: nothing marshals, and
        // nothing guards them but themselves. ----
        private static long _spinTicks, _activeWindowTicks;
        private static nint _pforOriginal, _wakeOriginal, _sleepOriginal; // the hooks' trampolines: the game's own functions
        private static nint _pforCrumb, _wakeCrumb, _sleepCrumb;

        [Function(CallingConventions.Microsoft)] private delegate uint CoreCountFn();
        [Function(CallingConventions.Microsoft)] private delegate nint PforCtorFn(nint self, int begin, int end, int jobType, int maxThreads, nint taskSystem);
        [Function(CallingConventions.Microsoft)] private delegate void WakeWorkersFn(nint bucket, int count);
        [Function(CallingConventions.Microsoft)] private delegate void WorkerSleepFn(nint wakeSignal);

        /// <summary>Whether the worker entry hook is in: natively, each worker pinned to its cpu (see <see cref="PinWorkers"/>).</summary>
        internal static bool WorkersPinned { get; private set; }

        /// <summary>Whether a worker waits for work in the spin-wait hook.</summary>
        internal static bool Spinning => _sleepOriginal != 0;

        /// <summary>Whether the main thread gets pinned to its cpu at the game's first hour.</summary>
        internal static bool PinsMain => State.ThreadAffinity && _mainCpu != MaxCpus;

        internal static PerfFeature Install(ref PerfState state)
        {
            var (cores, clusters, efficiency) = Layout();
            var (mainCpu, workers, hybrid) = ChooseCpus(cores, clusters, efficiency, state.AllowSmt);
            _mainCpu = mainCpu;
            _workers = workers;
            _recommended = Recommended(state.WorkerThreads, workers.Length);
            Log.Info($"perf: threads: {cores.Length} cores ({(hybrid ? "hybrid" : "all alike")}), the main thread on cpu {mainCpu}, workers on cpu{string.Concat(workers.Select(cpu => $" {cpu}"))}, {_recommended + 1} threads in all");

            _spinTicks = (long)state.SpinMicroseconds * state.QpcFrequency / 1_000_000;
            _activeWindowTicks = 50_000 * state.QpcFrequency / 1_000_000; // the simulation counts as running within 50 ms of its last tick

            var names = "";
            if (state.ThreadAffinity || state.WorkerThreads > 0)
            {
                // InitTaskSystem spawns GetCoreCount() - 1 workers: the count is what tells it how many cores to use.
                Patches.Hook<CoreCountFn>(state.get_core_count, () => (uint)Math.Clamp(_recommended + 1, 4, 64));
                names += " core count";
            }
            if (state.ThreadAffinity)
            {
                // In version.dll, not here: a worker's thread lives inside its entry for the whole session, and an access
                // violation in a game task must unwind to the game's own handlers, not into a managed frame (.NET ends the process).
                if (State.worker_index_offset == 0) Log.Info("perf: threads: worker pinning is off: a game update hid the worker's index offset");
                else if (PinWorkers(GetProcAddress(GetModuleHandleW("version.dll"), "hm_perf_workers_install"), state.worker_entry, _workers, State.worker_index_offset)) // ours: the one in the game's folder
                    names += " worker threads";
            }
            if (state.DynamicChunking || state.SmartBatching)
            {
                _pforCrumb = Crumb(state.pfor_ctor);
                _pforOriginal = Patches.HookPointer<PforCtorFn>(state.pfor_ctor, (delegate* unmanaged<nint, int, int, int, int, nint, nint>)&PforCtor).OriginalFunctionAddress;
                names += " work chunks";
            }
            if (state.WakeAllFix)
            {
                _wakeCrumb = Crumb(state.wake_workers);
                _wakeOriginal = Patches.HookPointer<WakeWorkersFn>(state.wake_workers, (delegate* unmanaged<nint, int, void>)&WakeWorkers).OriginalFunctionAddress;
                names += " wake all";
            }
            if (state.SpinWait && state.SpinMicroseconds > 0 && state.wake_state_offset != 0)
            {
                _sleepCrumb = Crumb(state.worker_sleep);
                _sleepOriginal = Patches.HookPointer<WorkerSleepFn>(state.worker_sleep, (delegate* unmanaged<nint, void>)&WorkerSleep).OriginalFunctionAddress;
                names += " spin wait";
            }
            if (names.Length == 0) return 0; // nothing to do here: no bit and no log line
            Log.Info($"perf: threads:{names}");
            return PerfFeature.Threads;
        }

        /// <summary>Pins the main thread to its cpu: once, from the game's first hourly tick.</summary>
        internal static void PinMain()
        {
            if (_pinned != 0 || !PinsMain) return;
            _pinned = 1;
            _ = SetThreadAffinityMask(-2, (nint)1 << _mainCpu);
        }

        /// <summary>
        /// Hooks the workers' thread entry natively: <paramref name="install"/> is version.dll's hm_perf_workers_install,
        /// which detours <paramref name="entry"/> (CTaskWorker::ThreadEntry) to set the current thread's affinity to the cpu
        /// of <paramref name="cpus"/> that the worker's index (the int at <paramref name="indexOffset"/>) picks, then jump to
        /// the game's own entry. False, pinning off, without the export or when it would not take the hook.
        /// </summary>
        internal static bool PinWorkers(nint install, nint entry, byte[] cpus, int indexOffset)
        {
            WorkersPinned = false;
            if (install != 0 && entry != 0 && cpus.Length != 0 && indexOffset != 0)
            {
                Span<byte> first = stackalloc byte[16];
                new ReadOnlySpan<byte>((void*)entry, 16).CopyTo(first);
                fixed (byte* list = cpus)
                    if (((delegate* unmanaged<nint, byte*, int, int, int>)install)(entry, list, cpus.Length, indexOffset) == 1)
                    {
                        lock (Image.Gate) // the game's first bytes, so signature scans still match the hooked entry
                            if (Patches.Originals.TryAdd(entry, first.ToArray())) Patches.OriginalsVersion++;
                        WorkersPinned = true;
                        return true;
                    }
            }
            Log.Info("perf: threads: worker pinning is off: version.dll has no hm_perf_workers_install or could not hook the worker entry (rebuild bootstrap\\)");
            return false;
        }

        // ---- the hot hooks: the game calls these as native code ----

        // What CPdxParallelFor is given, as ints from the descriptor: [begin, end) handed out to at most max_threads
        // workers in chunks. The rest of it (task system, priority) is not looked at.
        private const int Begin = 3, End = 4, MaxThreads = 5, ChunkSize = 6, JobType = 7;
        private const int ChunksPerThread = 4, MinItemsForChunking = 8, SerialThreshold = 2, FineBatchThreshold = 4096, FineBatchMax = 32;

        /// <summary>
        /// A parallel loop's constructor. The game's runs first, then its descriptor is cut to fit the workers, unless it
        /// runs serially or on one thread anyway.
        /// </summary>
        [UnmanagedCallersOnly]
        private static nint PforCtor(nint self, int begin, int end, int jobType, int maxThreads, nint taskSystem)
        {
            var crumb = Breadcrumb.Enter(_pforCrumb);
            var result = self; // what the game gets if its own constructor threw
            try
            {
                result = ((delegate* unmanaged<nint, int, int, int, int, nint, nint>)_pforOriginal)(self, begin, end, jobType, maxThreads, taskSystem);
                if (result != 0)
                {
                    var descriptor = (int*)result;
                    if (descriptor[JobType] != 3 && descriptor[MaxThreads] > 1)
                        Chunk(ref descriptor[JobType], ref descriptor[ChunkSize], descriptor[Begin], descriptor[End], descriptor[MaxThreads], State.DynamicChunking, State.SmartBatching);
                }
            }
            catch (Exception e) { Log.Once("perf: parallel-for constructor", e); }
            finally { Breadcrumb.Leave(crumb); }
            return result;
        }

        /// <summary>
        /// Cuts the loop [begin, end) to fit at most <paramref name="maxThreads"/> workers, changing the descriptor in
        /// place. Job type: 0 fixed chunks, 1 balanced, 2 one item per chunk, 3 serial.
        /// </summary>
        internal static void Chunk(ref int jobType, ref int chunkSize, int begin, int end, int maxThreads, bool dynamicChunking, bool smartBatching)
        {
            var count = end - begin;
            if (smartBatching && count > 0 && count <= SerialThreshold)
            {
                // Tiny loops run inline: setting them up as tasks costs more than the loop.
                jobType = 3;
                chunkSize = -1;
                return;
            }
            if (dynamicChunking && jobType == 0 && count >= MinItemsForChunking)
            {
                // Fixed chunks cut to fit the workers, so no one waits at the barrier for a giant one.
                chunkSize = Math.Min(chunkSize, Math.Max(1, count / Math.Max(1, maxThreads * ChunksPerThread)));
                return;
            }
            if (smartBatching && jobType == 2 && count >= FineBatchThreshold)
                // Large one-item-per-chunk loops hand out several items at a time, 16 chunks a worker or more.
                chunkSize = Math.Max(chunkSize, Math.Clamp(count / Math.Max(1, maxThreads * 16), 2, FineBatchMax));
        }

        // CTaskSystem::AddTask halves the number of tasks before waking the workers: the full count wakes all that are needed.
        [UnmanagedCallersOnly]
        private static void WakeWorkers(nint bucket, int count)
        {
            var crumb = Breadcrumb.Enter(_wakeCrumb);
            try
            {
                if (State.WakeAllFix && count > 0 && count <= 32) count *= 2;
                ((delegate* unmanaged<nint, int, void>)_wakeOriginal)(bucket, count);
            }
            catch (Exception e) { Log.Once("perf: wake workers", e); }
            finally { Breadcrumb.Leave(crumb); }
        }

        // While the simulation ticks, a worker about to sleep first waits briefly for work: a kernel wake costs far more.
        [UnmanagedCallersOnly]
        private static void WorkerSleep(nint wakeSignal)
        {
            var crumb = Breadcrumb.Enter(_sleepCrumb);
            try
            {
                var offset = State.wake_state_offset;
                if (wakeSignal != 0 && offset != 0 && _spinTicks > 0)
                {
                    var last = Volatile.Read(ref State.LastTickQpc);
                    var now = Now();
                    if (last != 0 && now - last <= _activeWindowTicks)
                    {
                        var state = (byte*)wakeSignal + offset;
                        for (var deadline = now + _spinTicks; Now() < deadline;)
                        {
                            int k;
                            for (k = 0; k < 16 && Volatile.Read(ref *state) != 2; k++) Thread.SpinWait(4);
                            if (k < 16) break; // signalled: the original returns at once instead of sleeping
                        }
                    }
                }
                ((delegate* unmanaged<nint, void>)_sleepOriginal)(wakeSignal);
            }
            catch (Exception e) { Log.Once("perf: worker sleep", e); }
            finally { Breadcrumb.Leave(crumb); }
        }

        // ---- the CPU layout ----

        /// <summary>The CPU layout as Windows tells it: the physical cores, their last-level caches, and per cpu the efficiency class.</summary>
        internal static (ulong[] Cores, ulong[] Clusters, uint[] Efficiency) Layout() => (ReadCores(), ReadClusters(), ReadEfficiencies());

        /// <summary>How many workers to ask for: the setting when it says, else one per worker cpu, from 3 to 16.</summary>
        internal static int Recommended(int workerThreads, int workerCpus) =>
            workerThreads > 0 ? Math.Clamp(workerThreads, 1, 63) : Math.Clamp(workerCpus, 3, 16);

        /// <summary>
        /// Which logical cpus the threads take, from the CPU layout: <paramref name="cores"/> (masks of their cpus), the
        /// processors sharing a last-level cache in <paramref name="clusters"/>, and per cpu in <paramref name="efficiency"/>
        /// 0 (Windows did not say) or one above the class, higher being faster. The main thread and the workers get
        /// separate cores, on the cache side with the most fast cores (the bigger one on a tie). The workers come in the
        /// order they are handed out: the other fast cores of the main thread's side, with SMT their other threads (the
        /// main core's own thread last), and, when fewer than four came of that, the other sides' fast cores and the slower ones.
        /// Returns the main thread's cpu (64: none), the workers', and whether the CPU mixes faster and slower cores.
        /// </summary>
        internal static (int MainCpu, byte[] Workers, bool Hybrid) ChooseCpus(ulong[] cores, ulong[] clusters, uint[] efficiency, bool allowSmt)
        {
            if (clusters.Length == 0)
            {
                ulong all = 0;
                foreach (var core in cores) all |= core; // one cache for everyone
                clusters = [all];
            }

            uint Class(ulong core)
            {
                var first = BitOperations.TrailingZeroCount(core);
                return first < efficiency.Length ? efficiency[first] : 0;
            }
            bool In(ulong core, ulong cluster) => (core & cluster) != 0;

            var maxEfficiency = 0u;
            foreach (var core in cores) maxEfficiency = Math.Max(maxEfficiency, Class(core));
            var hybrid = false;
            foreach (var core in cores) hybrid |= Class(core) is not 0 && Class(core) != maxEfficiency;
            bool IsFast(ulong core) => !hybrid || Class(core) == maxEfficiency;
            int Fast(ulong cluster)
            {
                var count = 0;
                foreach (var core in cores) count += In(core, cluster) && IsFast(core) ? 1 : 0;
                return count;
            }

            // The cache side with the most fast cores, the bigger one on a tie.
            var side = clusters[0];
            foreach (var cluster in clusters.Skip(1))
                if (Fast(cluster) > Fast(side) || (Fast(cluster) == Fast(side) && BitOperations.PopCount(cluster) > BitOperations.PopCount(side)))
                    side = cluster;

            var main = 0;
            while (main < cores.Length && !(In(cores[main], side) && IsFast(cores[main]))) main++;
            if (main == cores.Length) // no fast one there: the first core of the side will do
                for (main = 0; main < cores.Length && !In(cores[main], side); main++) { }
            var mainCpu = main < cores.Length ? BitOperations.TrailingZeroCount(cores[main]) : MaxCpus;

            var workers = new List<byte>(MaxCpus);
            void Add(int cpu)
            {
                if (cpu < MaxCpus && cpu != mainCpu && !workers.Contains((byte)cpu)) workers.Add((byte)cpu);
            }
            // The other fast cores on the main core's cache side come first.
            for (var core = 0; core < cores.Length; core++)
                if (core != main && IsFast(cores[core]) && In(cores[core], side)) Add(BitOperations.TrailingZeroCount(cores[core]));
            if (allowSmt)
                // The other threads of the cores already taken, the main core's own thread last.
                for (var pass = 0; pass < 3; pass++)
                    for (var core = 0; core < cores.Length; core++)
                    {
                        var siblings = cores[core] & ~(1UL << BitOperations.TrailingZeroCount(cores[core]));
                        var take = pass switch
                        {
                            0 => core != main && In(cores[core], side),
                            1 => !In(cores[core], side),
                            _ => core == main,
                        };
                        if (!take) continue;
                        while (siblings != 0)
                        {
                            Add(BitOperations.TrailingZeroCount(siblings));
                            siblings &= siblings - 1;
                        }
                    }
            // Too few fast ones of our own: the fast cores of the other cache sides, then the slower cores.
            if (workers.Count < 4)
                for (var core = 0; core < cores.Length; core++)
                    if (!In(cores[core], side) && IsFast(cores[core])) Add(BitOperations.TrailingZeroCount(cores[core]));
            if (workers.Count < 4)
                for (var core = 0; core < cores.Length; core++)
                    if (!IsFast(cores[core])) Add(BitOperations.TrailingZeroCount(cores[core]));
            if (workers.Count == 0 && mainCpu < MaxCpus) workers.Add((byte)mainCpu); // one core only: it is shared
            return (mainCpu, workers.ToArray(), hybrid);
        }

        /// <summary>Per cpu the efficiency class plus one, so that 0 can mean "not told".</summary>
        private static uint[] ReadEfficiencies()
        {
            var efficiency = new uint[MaxCpus];
            if (Query(RelationProcessorCore) is not { } buffer) return efficiency;
            fixed (byte* first = buffer)
                for (var record = (ProcessorInfo*)first; record < (ProcessorInfo*)(first + buffer.Length); record = (ProcessorInfo*)((byte*)record + record->Size))
                {
                    var groups = &record->FirstGroup;
                    for (var g = 0; g < record->GroupCount; g++)
                    {
                        if (groups[g].Group != 0) continue; // one processor group is all that is used
                        for (var cpu = 0; cpu < MaxCpus; cpu++)
                            if (((ulong)groups[g].Mask & (1UL << cpu)) != 0)
                                efficiency[cpu] = Math.Max(efficiency[cpu], (uint)record->EfficiencyClass + 1);
                    }
                }
            return efficiency;
        }

        /// <summary>One entry per physical core, which is what the workers are spread over; without the layout, every thread is a core of its own.</summary>
        private static ulong[] ReadCores()
        {
            var size = 0u;
            if (!GetLogicalProcessorInformation(0, ref size))
            {
                var buffer = new byte[size];
                fixed (byte* first = buffer)
                    if (GetLogicalProcessorInformation((nint)first, ref size))
                    {
                        var cores = new List<ulong>();
                        for (var info = (LogicalProcessorInformation*)first; info < (LogicalProcessorInformation*)(first + size) && cores.Count < MaxCpus; info++)
                            if (info->Relationship == RelationProcessorCore) cores.Add((ulong)info->Mask);
                        if (cores.Count > 0) return [.. cores];
                    }
            }
            GetSystemInfo(out var system);
            var threads = new List<ulong>();
            for (var cpu = 0; cpu < system.NumberOfProcessors && cpu < MaxCpus; cpu++) threads.Add(1UL << cpu);
            return threads.Count > 0 ? [.. threads] : [1];
        }

        /// <summary>The last-level caches (level 3) of processor group 0, a mask of processors each: what the workers' two sides are made of. None when Windows tells none.</summary>
        private static ulong[] ReadClusters()
        {
            if (Query(RelationCache) is not { } buffer) return [];
            var clusters = new List<ulong>();
            fixed (byte* first = buffer)
                for (var record = (CacheInfo*)first; record < (CacheInfo*)(first + buffer.Length); record = (CacheInfo*)((byte*)record + record->Size))
                    if (record->Relationship == RelationCache && record->Level == 3 && record->FirstGroup.Group == 0)
                        clusters.Add((ulong)record->FirstGroup.Mask);
            return [.. clusters];
        }

        /// <summary>GetLogicalProcessorInformationEx's answer on <paramref name="relationship"/>: null when it cannot be had.</summary>
        private static byte[]? Query(int relationship)
        {
            const int errorInsufficientBuffer = 122;
            var size = 0u;
            if (GetLogicalProcessorInformationEx(relationship, 0, ref size) || Marshal.GetLastPInvokeError() != errorInsufficientBuffer) return null;
            var buffer = new byte[size];
            fixed (byte* first = buffer) return GetLogicalProcessorInformationEx(relationship, (nint)first, ref size) ? buffer : null;
        }

        /// <summary>GetLogicalProcessorInformationEx's processor-core record by its x64 offsets (PROCESSOR_RELATIONSHIP after the header).</summary>
        [StructLayout(LayoutKind.Explicit)]
        private struct ProcessorInfo
        {
            [FieldOffset(0)] public int Relationship;
            [FieldOffset(4)] public uint Size;
            [FieldOffset(9)] public byte EfficiencyClass; // higher is faster
            [FieldOffset(30)] public ushort GroupCount;
            [FieldOffset(32)] public GroupAffinity FirstGroup;
        }

        /// <summary>
        /// Its cache record (CACHE_RELATIONSHIP after the header), whose group lies 8 bytes further on than a processor
        /// record's: the level, and the processors sharing the cache.
        /// </summary>
        [StructLayout(LayoutKind.Explicit)]
        private struct CacheInfo
        {
            [FieldOffset(0)] public int Relationship;
            [FieldOffset(4)] public uint Size;
            [FieldOffset(8)] public byte Level; // 1 to 3
            [FieldOffset(38)] public ushort GroupCount;
            [FieldOffset(40)] public GroupAffinity FirstGroup;
        }

        /// <summary>GROUP_AFFINITY: a processor group's mask, and which group.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 16)]
        private struct GroupAffinity
        {
            [FieldOffset(0)] public nint Mask;
            [FieldOffset(8)] public ushort Group;
        }

        /// <summary>GetLogicalProcessorInformation's record on x64 (32 bytes), of which the mask and the relationship are read.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 32)]
        private struct LogicalProcessorInformation
        {
            [FieldOffset(0)] public nint Mask;
            [FieldOffset(8)] public int Relationship;
        }

        /// <summary>SYSTEM_INFO on x64: dwNumberOfProcessors is at 32.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 48)]
        private struct SystemInfo
        {
            [FieldOffset(32)] public uint NumberOfProcessors;
        }

        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial nint SetThreadAffinityMask(nint thread, nint mask);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetLogicalProcessorInformationEx(int relationshipType, nint buffer, ref uint returnedLength);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetLogicalProcessorInformation(nint buffer, ref uint returnedLength);

        [LibraryImport("kernel32.dll")]
        private static partial void GetSystemInfo(out SystemInfo system);
    }
}
