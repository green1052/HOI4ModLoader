using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HOI4ModLoader;

internal static unsafe partial class Perf
{
    /// <summary>
    /// The read-phase caches and the AI cores handed out longest first: the supply and AI updates each open an "epoch", and
    /// inside one the read-only checks answer from a per-thread cache until it ends.
    /// </summary>
    internal static class Caches
    {
        internal const int CacheSize = 4096; // a power of two
        private const int EmaSize = 4096, EmaProbes = 32, MaxAiCores = 8192;

        [Function(CallingConventions.Microsoft)] private delegate ulong SupplyUpdateFn(ulong a1, ulong a2);
        [Function(CallingConventions.Microsoft)] private delegate ulong AiUpdateFn(nint gamestate, nint aiCores);
        [Function(CallingConventions.Microsoft)] private delegate void AicoreUpdateFn(nint aiCore);
        [Function(CallingConventions.Microsoft)] private delegate int AdjacencyCheckFn(nint rule, nint countryTag, nint outReason);
        [Function(CallingConventions.Microsoft)] private delegate byte DecisionAvailableFn(nint decision, nint countryTag);

        /// <summary>A read-phase cache's entry: the epoch it was stored in, its key and the answer.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct EpochEntry { public ulong Epoch, KeyA, KeyB; public long Value; }

        /// <summary>An AI core's cost: how long its updates took, and where its pointer was in the game's array.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct AiCost { public long Ticks; public int Index; }

        private static readonly long[] EmaKeys = new long[EmaSize], EmaValues = new long[EmaSize]; // per aiCore pointer, without a lock
        private static readonly IComparer<AiCost> LongestFirst = Comparer<AiCost>.Create((x, y) => x.Ticks != y.Ticks ? y.Ticks.CompareTo(x.Ticks) : x.Index.CompareTo(y.Index));
        private static nint* _saved; // the AI cores in the game's order, and their costs: MaxAiCores each
        private static AiCost* _costs;

        // An epoch is one read phase (a supply or AI update); entries live only inside the epoch they were stored in.
        // Game threads read the active one while the updating thread writes it: Interlocked.
        private static long _nextEpoch = 1, _activeEpoch;
        private static bool _epochEnabled, _lpt;
        private static nint _adjacencyOriginal, _decisionOriginal, _adjacencyCrumb, _decisionCrumb;
        private static int _selfTests;

        [ThreadStatic] private static EpochEntry* _adjacency, _decision; // each thread its own: no lock

        internal static PerfFeature Install(ref PerfState state)
        {
            var readPhase = state.ReadonlyCache || state.ModTriggerCache;
            if (!(readPhase || state.AiScheduling)) return 0;
            if (!SelfTest())
            {
                Log.Info("perf: the read cache failed its self-test, off");
                return 0;
            }
            _epochEnabled = readPhase;
            _lpt = false;
            var bits = (PerfFeature)0;
            var what = "";
            IHook<SupplyUpdateFn>? supply = null;
            if (readPhase)
                supply = Patches.Hook<SupplyUpdateFn>(state.supply_update, (a1, a2) => SupplyUpdate(supply!, a1, a2));
            IHook<AiUpdateFn>? ai = null;
            ai = Patches.Hook<AiUpdateFn>(state.ai_update, (gamestate, cores) => AiUpdate(ai!, gamestate, cores));
            if (state.AiScheduling)
            {
                IHook<AicoreUpdateFn>? core = null;
                core = Patches.Hook<AicoreUpdateFn>(state.aicore_parallel, self => AiCoreUpdate(core!, self));
                _saved = (nint*)NativeMemory.AllocZeroed(MaxAiCores, (nuint)sizeof(nint));
                _costs = (AiCost*)NativeMemory.AllocZeroed(MaxAiCores, (nuint)sizeof(AiCost));
                _lpt = true;
                bits |= PerfFeature.AiLpt;
                what += " AI longest-first,";
            }
            if (state.ReadonlyCache)
            {
                _adjacencyCrumb = Crumb(state.adjacency_check);
                _adjacencyOriginal = Patches.HookPointer<AdjacencyCheckFn>(state.adjacency_check, (delegate* unmanaged<nint, int*, void*, int>)&AdjacencyCheck).OriginalFunctionAddress;
                bits |= PerfFeature.ReadCache;
                what += " adjacency cache,";
            }
            if (state.ModTriggerCache)
            {
                _decisionCrumb = Crumb(state.decision_available);
                _decisionOriginal = Patches.HookPointer<DecisionAvailableFn>(state.decision_available, (delegate* unmanaged<nint, int*, byte>)&DecisionAvailable).OriginalFunctionAddress;
                bits |= PerfFeature.ModCache;
                what += " decision cache,";
            }
            Log.Info($"perf: read phases:{what} (supply {On(supply != null)}, AI hooked)");
            return bits;

            static string On(bool hooked) => hooked ? "hooked" : "as is";
        }

        /// <summary>
        /// Starts a read phase and returns the epoch it replaces, for <see cref="EpochEnd"/> (0: none was active).
        /// Multiplayer: none starts, and the active one is returned: outside a read phase there is none, so the caches
        /// bypass, and inside one the current epoch serves on.
        /// </summary>
        internal static ulong EpochBegin()
        {
            if (Multiplayer) return (ulong)Interlocked.Read(ref _activeEpoch);
            var fresh = (ulong)Interlocked.Increment(ref _nextEpoch) - 1; // the counter starts at 1: no epoch is ever 0
            return (ulong)Interlocked.Exchange(ref _activeEpoch, (long)fresh);
        }

        internal static void EpochEnd(ulong previous) => Interlocked.Exchange(ref _activeEpoch, (long)previous);

        /// <summary>The epoch of the read phase this thread is in; 0 outside one, when nothing may be answered from a cache.</summary>
        internal static ulong ActiveEpoch => (ulong)Interlocked.Read(ref _activeEpoch);

        // ---- the cache ----

        /// <summary>mix64: xorshift-multiply.</summary>
        internal static ulong Mix64(ulong x)
        {
            x ^= x >> 30;
            x *= 0xbf58476d1ce4e5b9;
            x ^= x >> 27;
            x *= 0x94d049bb133111eb;
            return x ^ (x >> 31);
        }

        private static ulong Slot(ulong a, ulong b) => Mix64(a ^ (b * 0x9e3779b97f4a7c15)) & (CacheSize - 1);

        /// <summary>The value stored for (a, b) in <paramref name="epoch"/>: false when there is none, or the epoch is over.</summary>
        internal static bool Lookup(EpochEntry* table, ulong epoch, ulong a, ulong b, out long value)
        {
            value = 0;
            if (table == null) return false;
            var entry = table + Slot(a, b);
            if (epoch == 0 || entry->Epoch != epoch || entry->KeyA != a || entry->KeyB != b) return false;
            value = entry->Value;
            return true;
        }

        /// <summary>Remembers the value of (a, b) until the epoch changes.</summary>
        internal static void Store(EpochEntry* table, ulong epoch, ulong a, ulong b, long value)
        {
            if (table == null) return;
            var entry = table + Slot(a, b);
            entry->Epoch = epoch;
            entry->KeyA = a;
            entry->KeyB = b;
            entry->Value = value;
        }

        // ---- the AI cores' costs ----

        /// <summary>A cost blended over time: the first sample, then a quarter of the newest each time.</summary>
        internal static long Blend(long previous, long sample) => previous == 0 ? sample : (previous * 3 + sample) >> 2;

        internal static long EmaGet(ulong key)
        {
            var slot = Mix64(key) & (EmaSize - 1);
            for (var probe = 0; probe < EmaProbes; probe++, slot = (slot + 1) & (EmaSize - 1))
            {
                var found = Volatile.Read(ref EmaKeys[slot]);
                if (found == (long)key) return Volatile.Read(ref EmaValues[slot]);
                if (found == 0) return 0;
            }
            return 0;
        }

        internal static void EmaUpdate(ulong key, long sample)
        {
            var slot = Mix64(key) & (EmaSize - 1);
            for (var probe = 0; probe < EmaProbes; probe++)
            {
                var found = Volatile.Read(ref EmaKeys[slot]);
                if (found == (long)key)
                {
                    var previous = Interlocked.CompareExchange(ref EmaValues[slot], 0, 0);
                    Volatile.Write(ref EmaValues[slot], Blend(previous, sample));
                    return;
                }
                if (found == 0)
                {
                    if (Interlocked.CompareExchange(ref EmaKeys[slot], (long)key, 0) == 0)
                    {
                        Volatile.Write(ref EmaValues[slot], sample);
                        return;
                    }
                    continue; // another thread took the slot: read it again
                }
                slot = (slot + 1) & (EmaSize - 1);
            }
        }

        /// <summary>Puts the longest AI cores first, by their blended costs (ties: the game's order). False, leaving all as it was, while no cost is known yet.</summary>
        internal static bool Reorder(nint* data, int count)
        {
            if (_saved == null || _costs == null) return false;
            new ReadOnlySpan<nint>(data, count).CopyTo(new Span<nint>(_saved, count));
            var any = false;
            for (var i = 0; i < count; i++)
            {
                var ticks = EmaGet((ulong)data[i]);
                _costs[i] = new AiCost { Ticks = ticks, Index = i };
                any |= ticks != 0;
            }
            if (!any) return false;
            new Span<AiCost>(_costs, count).Sort(LongestFirst);
            for (var i = 0; i < count; i++) data[i] = _saved[_costs[i].Index];
            return true;
        }

        /// <summary>
        /// The game's order back, as <see cref="Reorder"/> left it in its scratch: only while the array still holds exactly
        /// what <see cref="Reorder"/> wrote into it. A core the update added, removed or replaced meanwhile makes the game's
        /// order stand, or a pointer to a freed core would go back in.
        /// </summary>
        internal static void Restore(nint* data, int count)
        {
            for (var i = 0; i < count; i++)
                if (data[i] != _saved[_costs[i].Index]) return;
            new Span<nint>(_saved, count).CopyTo(new Span<nint>(data, count));
        }

        /// <summary>The self-test: the cache and the blend on known answers. A false result keeps them from installing.</summary>
        internal static bool SelfTest()
        {
            var previous = EpochBegin();
            var table = (EpochEntry*)NativeMemory.AllocZeroed(CacheSize, (nuint)sizeof(EpochEntry));
            var ok = !Lookup(table, ActiveEpoch, 11, 22, out var value);
            Store(table, ActiveEpoch, 11, 22, 7);
            ok &= Lookup(table, ActiveEpoch, 11, 22, out value) && value == 7;
            ok &= !Lookup(table, ActiveEpoch, 11, 23, out value);
            var first = ActiveEpoch;
            EpochEnd(previous);
            EpochBegin();
            ok &= first != 0 && ActiveEpoch != first && !Lookup(table, ActiveEpoch, 11, 22, out value); // a new epoch forgets
            EpochEnd(previous);
            NativeMemory.Free(table);
            var key = 0x1234UL + ((ulong)Interlocked.Increment(ref _selfTests) << 32); // a key of this run alone: the table is never cleared
            ok &= EmaGet(key) == 0;
            EmaUpdate(key, 100);
            ok &= EmaGet(key) == 100;
            EmaUpdate(key, 200);
            return ok && EmaGet(key) == 125;
        }

        // ---- the hooks ----

        private static ulong SupplyUpdate(IHook<SupplyUpdateFn> hook, ulong a1, ulong a2)
        {
            if (!_epochEnabled) return hook.OriginalFunction(a1, a2);
            var previous = EpochBegin();
            try { return hook.OriginalFunction(a1, a2); }
            finally { EpochEnd(previous); }
        }

        private static ulong AiUpdate(IHook<AiUpdateFn> hook, nint gamestate, nint aiCores)
        {
            var count = 0;
            var reordered = false;
            var data = aiCores != 0 ? *(nint**)aiCores : null; // CPdxPtrArray: the pointers, then capacity and size as ints
            var size = data != null ? *(int*)(aiCores + 0xC) : 0;
            if (_lpt && !Multiplayer && size > 2 && size <= MaxAiCores && Reorder(data, size))
            {
                count = size;
                reordered = true;
            }
            var previous = _epochEnabled ? EpochBegin() : 0;
            try { return hook.OriginalFunction(gamestate, aiCores); }
            finally
            {
                if (_epochEnabled) EpochEnd(previous);
                // The game's order back, so that what follows sees the array as it was.
                if (reordered && *(int*)(aiCores + 0xC) == count) Restore(*(nint**)aiCores, count);
            }
        }

        private static void AiCoreUpdate(IHook<AicoreUpdateFn> hook, nint aiCore)
        {
            var start = Now();
            hook.OriginalFunction(aiCore);
            var length = Now() - start;
            if (aiCore != 0 && length > 0) EmaUpdate((ulong)aiCore, length);
        }

        [UnmanagedCallersOnly]
        private static int AdjacencyCheck(nint rule, int* countryTag, void* outReason)
        {
            var original = (delegate* unmanaged<nint, int*, void*, int>)_adjacencyOriginal;
            var crumb = Breadcrumb.Enter(_adjacencyCrumb);
            try
            {
                var epoch = ActiveEpoch;
                if (epoch == 0 || outReason != null || rule == 0 || countryTag == null) return original(rule, countryTag, outReason);
                if (_adjacency == null) _adjacency = (EpochEntry*)NativeMemory.AllocZeroed(CacheSize, (nuint)sizeof(EpochEntry)); // once per thread
                ulong a = (ulong)rule, b = (uint)*countryTag;
                if (Lookup(_adjacency, epoch, a, b, out var cached)) return (int)cached;
                var value = original(rule, countryTag, outReason);
                Store(_adjacency, epoch, a, b, value);
                return value;
            }
            catch (Exception e) { Log.Once("perf: adjacency check", e); return original(rule, countryTag, outReason); }
            finally { Breadcrumb.Leave(crumb); }
        }

        [UnmanagedCallersOnly]
        private static byte DecisionAvailable(nint decision, int* countryTag)
        {
            var original = (delegate* unmanaged<nint, int*, byte>)_decisionOriginal;
            var crumb = Breadcrumb.Enter(_decisionCrumb);
            try
            {
                var epoch = ActiveEpoch;
                if (epoch == 0 || decision == 0 || countryTag == null) return original(decision, countryTag);
                if (_decision == null) _decision = (EpochEntry*)NativeMemory.AllocZeroed(CacheSize, (nuint)sizeof(EpochEntry)); // once per thread
                ulong a = (ulong)decision, b = (uint)*countryTag;
                if (Lookup(_decision, epoch, a, b, out var cached)) return (byte)cached;
                var value = original(decision, countryTag);
                Store(_decision, epoch, a, b, value);
                return value;
            }
            catch (Exception e) { Log.Once("perf: decision check", e); return original(decision, countryTag); }
            finally { Breadcrumb.Leave(crumb); }
        }
    }
}
