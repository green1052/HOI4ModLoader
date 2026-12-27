using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace Performance;

/// <summary>
/// The CPU as Windows describes it, and the task worker numbers derived from it.
/// </summary>
internal static unsafe class Cpu
{
    /// <summary>The layout, detected once by <see cref="Detect"/>.</summary>
    internal sealed class Layout
    {
        internal int LogicalCpus = 1, FastCpuSets, SlowCpuSets, MaxL3Kb, MinL3Kb = int.MaxValue, FastCores, SlowCores, UncachedCpus, CacheDomains, LargestCacheDomain;
        internal bool AsymmetricL3, Hybrid, UncachedCores, Wine, SteamDeck, Waitpkg, FastCoresSpanGroups;
        internal uint[] FastSets = [], SlowSets = [];
        internal ulong FastMask, TscKhz;

        /// <summary>Faster and slower cores in one package: Intel's P and E cores, or AMD's chiplets with different caches.</summary>
        internal bool Asymmetric => Hybrid || AsymmetricL3 || UncachedCores;
    }

    internal static readonly Layout Info = Detect();

    private const int RelationCache = 2;

    private static Layout Detect()
    {
        var l = new Layout();
        Kernel.GetSystemInfo(out var system);
        l.LogicalCpus = Math.Max(1, (int)system.Processors);
        l.Wine = NativeLibrary.TryLoad("ntdll.dll", out var ntdll) && NativeLibrary.TryGetExport(ntdll, "wine_get_version", out _);
        l.SteamDeck = Environment.GetEnvironmentVariable("SteamDeck") == "1";
        var leaf = X86Base.CpuId(0, 0).Eax;
        l.TscKhz = TscKhz(leaf);
        // The wait instructions need the CPU to have them (leaf 7, bit 5) and a native Windows: under Wine the probe is not attempted.
        l.Waitpkg = leaf >= 7 && (X86Base.CpuId(7, 0).Ecx & (1 << 5)) != 0 && !l.Wine;

        var caches = LastLevelCaches();
        var domains = 0;
        foreach (var (_, mask, size) in caches)
        {
            if (size == 0) continue;
            domains++;
            if (size > l.MaxL3Kb) { l.MaxL3Kb = size; l.LargestCacheDomain = BitOperations.PopCount(mask); }
            else if (size == l.MaxL3Kb) l.LargestCacheDomain = Math.Max(l.LargestCacheDomain, BitOperations.PopCount(mask));
            l.MinL3Kb = Math.Min(l.MinL3Kb, size);
        }
        if (l.MinL3Kb == int.MaxValue) l.MinL3Kb = l.MaxL3Kb;
        l.AsymmetricL3 = l.MaxL3Kb > 0 && l.MinL3Kb > 0 && l.MaxL3Kb >= l.MinL3Kb + l.MinL3Kb / 2;
        l.CacheDomains = domains > 0 ? domains : 1;

        if (Rows(caches) is { } rows)
        {
            byte fastest = 0, slowest = 255;
            foreach (var row in rows) { if (row.Efficiency > fastest) fastest = row.Efficiency; if (row.Efficiency < slowest) slowest = row.Efficiency; }
            if (rows.Length > 0) l.LogicalCpus = rows.Length;
            l.Hybrid = fastest > slowest;
            l.UncachedCores = l.MaxL3Kb > 0 && rows.Any(r => r.L3Kb == 0);
            var fast = new List<uint>();
            var slow = new List<uint>();
            var fastCores = new List<uint>();
            var slowCores = new List<uint>();
            if (l.Asymmetric)
            {
                ulong fastMask = 0;
                foreach (var row in rows)
                {
                    // Cores without a cache of their own are left alone: steering work to them starves it.
                    if (l.UncachedCores && row.L3Kb == 0) { l.UncachedCpus++; continue; }
                    var isFast = !(l.AsymmetricL3 && row.L3Kb != l.MaxL3Kb) && !(l.Hybrid && row.Efficiency != fastest);
                    if (isFast)
                    {
                        fast.Add(row.Id);
                        fastCores.Add((uint)(row.Group << 8 | row.Core));
                        if (row.Group == 0 && row.Logical < 64) fastMask |= 1UL << row.Logical;
                        else l.FastCoresSpanGroups = true;
                    }
                    else
                    {
                        slow.Add(row.Id);
                        slowCores.Add((uint)(row.Group << 8 | row.Core));
                    }
                }
                if (!l.FastCoresSpanGroups)
                {
                    if (Kernel.GetProcessAffinityMask(-1, out var process, out _) && process != 0) fastMask &= (ulong)process;
                    l.FastMask = fastMask;
                }
            }
            else foreach (var row in rows) fastCores.Add((uint)(row.Group << 8 | row.Core));
            l.FastCpuSets = fast.Count;
            l.SlowCpuSets = slow.Count;
            l.FastCores = fastCores.Distinct().Count();
            l.SlowCores = slowCores.Distinct().Count();
            l.FastSets = [.. fast];
            l.SlowSets = [.. slow];
        }
        l.LargestCacheDomain = l.LargestCacheDomain > 0 ? l.LargestCacheDomain
            : l.CacheDomains > 1 && l.LogicalCpus >= l.CacheDomains ? l.LogicalCpus / l.CacheDomains : l.LogicalCpus;
        return l;
    }

    /// <summary>
    /// The last level caches: for each, the processors sharing it. A record is Relationship (0), Size (4), Level (8),
    /// CacheSize in bytes (12), Reserved, GroupCount (38), then a GROUP_AFFINITY (Mask, Group) per group from 40.
    /// </summary>
    private static List<(ushort Group, ulong Mask, int SizeKb)> LastLevelCaches()
    {
        var caches = new List<(ushort, ulong, int)>();
        uint size = 0;
        if (Kernel.GetLogicalProcessorInformationEx(RelationCache, 0, ref size) || size == 0) return caches;
        var buffer = new byte[size];
        fixed (byte* first = buffer)
        {
            if (!Kernel.GetLogicalProcessorInformationEx(RelationCache, (nint)first, ref size)) return caches;
            for (var at = 0; at + 0x38 <= size;)
            {
                var recordSize = *(uint*)(first + at + 4);
                if (recordSize < 0x38 || recordSize > size - at) break;
                if (*(int*)(first + at) == RelationCache && first[at + 8] == 3)
                {
                    var kb = (int)(*(uint*)(first + at + 0xC) / 1024);
                    var groups = Math.Max(1, (int)*(ushort*)(first + at + 0x26));
                    for (var g = 0; g < groups; g++)
                        caches.Add((*(ushort*)(first + at + 0x30 + 16 * g), *(ulong*)(first + at + 0x28 + 16 * g), kb));
                }
                at += (int)recordSize;
            }
        }
        return caches;
    }

    private static int CacheKb(List<(ushort Group, ulong Mask, int SizeKb)> caches, ushort group, byte logical)
    {
        var bit = logical < 64 ? 1UL << logical : 0;
        foreach (var cache in caches)
            if (cache.Group == group && (cache.Mask & bit) != 0) return cache.SizeKb;
        return 0;
    }

    /// <summary>
    /// The CPU sets of the process: Id (8), Group (12), LogicalProcessorIndex (14), CoreIndex (15), EfficiencyClass (18), and
    /// with each the size of its last level cache. Null without GetSystemCpuSetInformation.
    /// </summary>
    private static (uint Id, ushort Group, byte Logical, byte Core, byte Efficiency, int L3Kb)[]? Rows(List<(ushort, ulong, int)> caches)
    {
        if (Kernel.CpuSets() is not { } buffer) return null;
        var rows = new List<(uint, ushort, byte, byte, byte, int)>();
        fixed (byte* first = buffer)
            for (var at = 0; at + 8 <= buffer.Length;)
            {
                var recordSize = *(uint*)(first + at);
                if (recordSize < 0x14 || recordSize > buffer.Length - at) break;
                if (*(int*)(first + at + 4) == 0)
                {
                    var group = *(ushort*)(first + at + 0xC);
                    var logical = first[at + 0xE];
                    rows.Add((*(uint*)(first + at + 8), group, logical, first[at + 0xF], first[at + 0x12], CacheKb(caches, group, logical)));
                }
                at += (int)recordSize;
            }
        return [.. rows];
    }

    /// <summary>
    /// The time stamp counter's rate in kHz: what the CPU says of itself (leaf 0x15, else 0x16), else timed against the
    /// performance counter; 0 when none of it works.
    /// </summary>
    private static ulong TscKhz(int maxLeaf)
    {
        if (maxLeaf >= 0x15)
        {
            var leaf = X86Base.CpuId(0x15, 0);
            var (denominator, numerator, crystal) = ((ulong)(uint)leaf.Eax, (ulong)(uint)leaf.Ebx, (ulong)(uint)leaf.Ecx);
            if (denominator != 0 && numerator != 0 && crystal != 0)
            {
                var hz = crystal / denominator * numerator + crystal % denominator * numerator / denominator;
                if (hz >= 100_000_000) return hz / 1000;
            }
        }
        if (maxLeaf >= 0x16)
        {
            var mhz = (ulong)(uint)X86Base.CpuId(0x16, 0).Eax & 0xFFFF;
            if (mhz is >= 100 and <= 20_000) return mhz * 1000;
        }
        if (!Instructions.HasClock) return 0;
        var frequency = Stopwatch.Frequency;
        if (frequency <= 0) return 0;
        var target = frequency >= 5000 ? frequency / 5000 : 1;
        var from = Stopwatch.GetTimestamp();
        var t0 = Instructions.Now();
        long to = from;
        for (var iteration = 0; iteration < 500_000; iteration++)
        {
            to = Stopwatch.GetTimestamp();
            if (to - from >= target) break;
            Sse.Pause();
        }
        var t1 = Instructions.Now();
        if (to <= from || t1 <= t0) return 0;
        var khz = (t1 - t0) * (double)frequency / ((to - from) * 1000.0);
        return khz is < 100_000 or > 20_000_000 ? 0 : (ulong)khz;
    }

    // ---- the worker count model ----
    //
    // A Universal Scalability Law throughput curve: n workers, each contending with the others for locks and caches, do
    // 1 / (1 + alpha (n - 1) + beta n (n - 1)) of the work of one. A chiplet has a cliff beyond the workers of one cache
    // domain, and on a hybrid CPU the slow cores count as a fraction of a fast one. The constants are the same for every
    // CPU; its layout picks the branch.

    private struct Model
    {
        internal double Alpha, Beta, DeltaBeta, Rho;
        internal int Max, FastAvailable, DomainWorkers;
        internal bool HybridWeighted, DomainCliff;
    }

    private static Model ModelOf(Layout t)
    {
        var m = new Model { Alpha = 0.06, Beta = 0.0065, Rho = 0.62, Max = 1, FastAvailable = 1 };
        var logical = t.LogicalCpus > 0 ? t.LogicalCpus : 1;
        var twoDomains = !t.Hybrid && (t.CacheDomains >= 2 || t.AsymmetricL3);
        if (t.SteamDeck)
        {
            m.Beta = 0.065;
            m.Max = Math.Min(logical, 8);
        }
        else if (t.AsymmetricL3)
        {
            m.Beta = 0.0042;
            m.DeltaBeta = 0.018;
            var fastLogical = t.FastCpuSets > 0 ? t.FastCpuSets : t.LargestCacheDomain > 0 ? t.LargestCacheDomain : logical > 1 ? logical / 2 : 1;
            m.DomainWorkers = fastLogical > 1 ? fastLogical - 1 : 1;
            m.Max = logical > 1 ? logical - 1 : 1;
            m.DomainCliff = true;
        }
        else if (t.Hybrid)
        {
            m.Beta = 0.00175;
            var fastUnits = t.SlowCores > 0 && t.FastCores > 0 ? t.FastCores : t.FastCpuSets;
            var slowUnits = t.SlowCores > 0 ? t.SlowCores : t.SlowCpuSets;
            var cached = fastUnits + slowUnits;
            var total = cached > 0 ? cached : logical > t.UncachedCpus ? logical - t.UncachedCpus : logical;
            m.Max = total > 1 ? total - 1 : 1;
            if (fastUnits > 0)
            {
                m.FastAvailable = fastUnits > 1 ? fastUnits - 1 : 1;
                m.HybridWeighted = slowUnits > 0;
            }
            else if (total > 2)
            {
                m.FastAvailable = Math.Max(1, total / 3);
                m.HybridWeighted = m.Max > m.FastAvailable;
            }
            if (m.FastAvailable > m.Max) m.FastAvailable = m.Max;
        }
        else if (t.MaxL3Kb >= 65536 && logical <= 16 && t.CacheDomains <= 1)
        {
            m.Beta = 0.0048;
            m.Max = logical > 2 ? logical - 2 : 1;
        }
        else if (twoDomains || logical > 16)
        {
            m.Max = logical > 1 ? logical - 1 : 1;
            if (twoDomains)
            {
                var domains = t.CacheDomains >= 2 ? t.CacheDomains : 2;
                var perDomain = t.LargestCacheDomain > 0 ? t.LargestCacheDomain : Math.Max(1, logical / domains);
                m.DomainWorkers = perDomain > 1 ? perDomain - 1 : 1;
                m.DeltaBeta = 0.015;
                m.DomainCliff = m.DomainWorkers < m.Max;
            }
        }
        else m.Max = logical > 1 ? logical - 1 : 1;
        m.Max = Math.Clamp(m.Max, 1, 64);
        return m;
    }

    private static double Throughput(in Model m, int n)
    {
        var nd = (double)n;
        var work = m.HybridWeighted ? (n <= m.FastAvailable ? nd : m.FastAvailable + m.Rho * (n - m.FastAvailable)) : nd;
        var cliff = m.DomainCliff && n > m.DomainWorkers ? 2 * m.DeltaBeta * m.DomainWorkers * (n - m.DomainWorkers) : 0;
        var denominator = 1 + m.Alpha * (nd - 1) + m.Beta * nd * (nd - 1) + cliff;
        return denominator > 0 ? work / denominator : 0;
    }

    /// <summary>The worker count near <paramref name="count"/> with the best throughput in [low, high].</summary>
    private static int Best(Model m, double count, int low, int high)
    {
        if (low > high) low = high;
        var best = low;
        var bestValue = Throughput(m, low);
        void Try(double candidate)
        {
            var n = (int)Math.Clamp(candidate, low, high);
            var value = Throughput(m, n);
            if (value > bestValue) { bestValue = value; best = n; }
        }
        Try(high);
        if (double.IsFinite(count) && count >= 1)
        {
            var floor = count >= high ? high : (int)Math.Floor(count);
            var ceiling = count >= high ? high : (int)Math.Ceiling(count);
            Try(floor);
            Try(ceiling);
            if (floor > low) Try(floor - 1);
            if (ceiling < high) Try(ceiling + 1);
        }
        return best;
    }

    /// <summary>The worker count with the best throughput on this CPU layout.</summary>
    internal static int OptimalWorkers(Layout t)
    {
        var m = ModelOf(t);
        if (m.HybridWeighted && m.FastAvailable < m.Max)
        {
            // Fast cores first; past them, the slow ones help only while they cost less than the contention they add.
            var fast = (double)m.FastAvailable;
            var denominator = 1 + m.Alpha * (fast - 1) + m.Beta * fast * (fast - 1);
            var rhoMinimum = denominator > 0 ? fast * (m.Alpha + 2 * m.Beta * fast) / denominator : 1;
            var best = Best(m, m.Beta > 0 ? Math.Sqrt((1 - m.Alpha) / m.Beta) : fast, 1, m.FastAvailable);
            if (m.Rho > rhoMinimum && m.Rho > 0 && m.Beta > 0)
            {
                var kappa = fast * (1 - m.Rho) / m.Rho;
                var radicand = kappa * kappa + (1 - m.Alpha) / m.Beta - kappa * (m.Alpha - m.Beta) / m.Beta;
                if (radicand > 0)
                {
                    var mixed = Best(m, -kappa + Math.Sqrt(radicand), m.FastAvailable, m.Max);
                    if (Throughput(m, mixed) > Throughput(m, best)) best = mixed;
                }
            }
            return best;
        }
        if (m.DomainCliff && m.DomainWorkers < m.Max)
        {
            // One cache domain first; past it, more only while the cross-domain cost leaves a gain.
            var best = Best(m, m.Beta > 0 ? Math.Sqrt((1 - m.Alpha) / m.Beta) : m.DomainWorkers, 1, m.DomainWorkers);
            var domain = (double)m.DomainWorkers;
            var cross = 1 - m.Alpha - 2 * m.DeltaBeta * domain * domain;
            if (cross > 0 && m.Beta > 0)
            {
                var across = Best(m, Math.Sqrt(cross / m.Beta), m.DomainWorkers, m.Max);
                if (Throughput(m, across) > Throughput(m, best)) best = across;
            }
            return best;
        }
        return Best(m, m.Beta > 0 ? Math.Sqrt((1 - m.Alpha) / m.Beta) : m.Max, 1, m.Max);
    }

    /// <summary>
    /// The normal priority worker count that leaves the main thread a core: at most the fast cores less one on an
    /// asymmetric CPU, 2 to 4 on a Steam Deck, else 4 to 12.
    /// </summary>
    internal static int SafeNormalWorkerCap(Layout t)
    {
        var optimal = OptimalWorkers(t);
        if (t.Asymmetric && t.FastCpuSets >= 2)
        {
            var units = t.Hybrid && t.SlowCores > 0 && t.FastCores >= 2 ? t.FastCores : t.FastCpuSets;
            return Math.Clamp(Math.Min(optimal, units >= 5 ? units - 1 : units), 4, 16);
        }
        if (t.SteamDeck) return Math.Clamp(optimal, 2, 4);
        return Math.Clamp(t.LogicalCpus > 0 ? optimal : 8, 4, 12);
    }

    /// <summary>
    /// The worker counts to ask of <see cref="OptimalWorkers"/> for requests as large as <paramref name="requestedNormal"/>
    /// and <paramref name="requestedLow"/>: never more than asked, and at most 2 low priority ones.
    /// </summary>
    internal static (int Normal, int Low) Recommend(Layout t, int requestedNormal, int requestedLow)
    {
        var logical = t.LogicalCpus > 0 ? t.LogicalCpus : 1;
        var cap = OptimalWorkers(t);
        if (t.SteamDeck) cap = Math.Min(cap, 4);
        else if (t.AsymmetricL3)
        {
            var fastLogical = t.FastCpuSets > 0 ? t.FastCpuSets : logical > 1 ? logical / 2 : 1;
            cap = Math.Min(cap, fastLogical > 1 ? fastLogical - 1 : 1);
        }
        else if (t.Hybrid) cap = Math.Min(cap, 16);
        else if (t.MaxL3Kb >= 65536 && logical <= 16) cap = Math.Min(cap, 14);
        else cap = Math.Min(cap, 12);
        if (cap < 1) cap = 1;
        return (Math.Min(requestedNormal, cap), Math.Min(2, requestedLow));
    }

    /// <summary>Whether spinning for work is kept off: on CPUs whose cores differ it starves the fast ones.</summary>
    internal static bool SpinHoldDisabled(Layout t) => t.Hybrid || t.AsymmetricL3 || t.UncachedCores || t.SteamDeck;

    // ---- which cores a thread runs on ----

    /// <summary>
    /// The calling thread may run on every CPU of the process or, on an asymmetric CPU with a hard <paramref name="pin"/>,
    /// on the fast ones only; either way its CPU sets are the fast ones.
    /// </summary>
    internal static void SteerCurrentToFastCores(bool pin)
    {
        if (Info.Wine) pin = false;
        const nint current = -2;
        if (Kernel.GetProcessAffinityMask(-1, out var process, out _) && process != 0)
        {
            _ = Kernel.SetThreadAffinityMask(current, process);
            if (pin && !Info.FastCoresSpanGroups && Info.FastMask != 0 && Info.Asymmetric)
            {
                var target = (nuint)(Info.FastMask & process);
                if (target != 0) _ = Kernel.SetThreadAffinityMask(current, target);
            }
        }
        else
        {
            // More CPUs than one affinity mask can say: whole processor groups instead.
            if (Kernel.GetThreadGroupAffinity(current, out var group) && Kernel.GetActiveProcessorCount(group.Group) is var cpus && cpus > 0)
            {
                var whole = cpus >= 64 ? nuint.MaxValue : nuint.MaxValue >> (64 - (int)cpus);
                if (whole != 0 && group.Mask != whole)
                {
                    group.Mask = whole;
                    _ = Kernel.SetThreadGroupAffinity(current, group, 0);
                }
            }
        }
        if (Info.FastSets.Length > 0) Kernel.SelectCpuSets(current, Info.FastSets);
    }

    /// <summary>Pins the thread to the fast cores (a hard <paramref name="pin"/> on an asymmetric CPU), and makes them its CPU sets.</summary>
    internal static bool SteerHandleToFastCores(nint thread, bool pin)
    {
        if (Info.Wine) pin = false;
        var steered = false;
        if (pin && !Info.FastCoresSpanGroups && Info.FastMask != 0 && Info.Asymmetric
            && Kernel.GetProcessAffinityMask(-1, out var process, out _) && process != 0)
        {
            var target = (nuint)(Info.FastMask & process);
            if (target != 0 && Kernel.SetThreadAffinityMask(thread, target) != 0) steered = true;
        }
        if (Info.FastSets.Length > 0 && Kernel.SelectCpuSets(thread, Info.FastSets)) steered = true;
        return steered;
    }

    /// <summary>Makes the slow cores the thread's CPU sets: a hint the scheduler may ignore.</summary>
    internal static bool SteerHandleToSlowCores(nint thread) => Info.SlowSets.Length > 0 && Kernel.SelectCpuSets(thread, Info.SlowSets);

    /// <summary>Keeps Windows from throttling the process' speed and timer, and raises its priority a little.</summary>
    internal static bool DisableBackgroundThrottle() => Kernel.RaisePriority() | Kernel.Untrottle(4) | Kernel.Untrottle(1);
}
