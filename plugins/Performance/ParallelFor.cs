using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The game's parallel-for loops (countries, AI, supply, trade), planned by <see cref="Lpt"/>. A driver ranks its
/// items when the loop starts, and its workers' lambdas then take the items in that order instead of fixed strides.
/// What is computed never changes: only which worker takes which item, and when.
/// </summary>
internal static unsafe class ParallelFor
{
    [Function(CallingConventions.Microsoft)] internal delegate void DriverFn(nint range, nint capture, nint manager, nint dependency, nint debug);
    [Function(CallingConventions.Microsoft)] internal delegate void WorkerFn(nint task);

    /// <summary>What a site's items are, and so how they are ranked and run.</summary>
    internal enum Kind : byte
    {
        Objects,       // a pointer array, the first thing the capture holds: the AI objects
        Hourly,        // the same, each run with a flag the capture also holds
        Ranked,        // a pointer array behind a ranking struct
        Countries,     // countries by index into the game state's country array
        CountrySlots,  // a supply system's country slots by index
        Nodes,         // a supply system's nodes by index, 0x320 bytes each
        Provinces,     // province indices
        Scores,        // score records of 0xD8 bytes
        Offers,        // trade offers of 24 bytes
        Partners,      // pointers to trade partners
    }

    /// <summary>A parallel-for site: the game functions it is made of, and its schedule. Found by <see cref="Resolve"/>.</summary>
    internal sealed class Site(string name, Kind kind)
    {
        internal readonly Lpt Schedule = new();
        internal nint Driver, Worker, Loop, Item; // the driver, its workers' lambda, its serial loop, its per-item function
        internal int Virtual = -1;                // an AI object's vtable slot to call, where there is no per-item function
        internal bool Swapped, Mixed, Direct;     // the country array and the indices the other way round; the capture told by two pointers; the lambda handed the context itself
        internal IHook<DriverFn>? DriverHook;
        internal IHook<WorkerFn>? WorkerHook;
        internal string Name => name;
        internal Kind Kind => kind;
    }

    private const string HourlyName = "countryHourlyUpdateOnlyChangeSafePrivateAndCache";
    private const string NonLocalName = "!_NonLocalNodes.Contains( NodeProvince )";
    private const string UnknownNodeName = "Unknown node type";
    private const string ActiveName = "!ActiveCountryIndices.IsEmpty() && \"Expected some active countries.\"";
    private const string MainThreadName = "ThreadIsMainThread() && \"Should not be called in a thread\"";
    private const string DayName = "country.daily_parallel";

    private static readonly byte[] HourlyLoop = [0x4C, 0x63, 0xC3, 0x48, 0x8B, 0x06, 0x48, 0x8B, 0x08, 0x8B, 0x56, 0x08, 0x4A, 0x8B, 0x0C, 0xC1, 0xE8];
    private static ReadOnlySpan<byte> ThirdArgumentCall => [0xFF, 0x50, 0x18];
    private static ReadOnlySpan<byte> RelationAnchor => [0x48, 0x83, 0xB9, 0xF8, 0x02, 0x00, 0x00, 0x00];
    private static ReadOnlySpan<byte> CapabilityCopy => [0x0F, 0x11, 0x8D, 0xD8, 0x01, 0x00, 0x00];
    private static ReadOnlySpan<byte> NodeStride => [0x48, 0x69, 0xC8, 0x20, 0x03, 0x00, 0x00];

    private static readonly Lpt.SlowCoreSpeed Speeds = new();
    private static readonly List<Site> Sites = [];
    private static int _fastShares = 4, _slowShares, _generation = 1, _nextFast, _nextSlow, _resetGeneration = 1;
    private static int _countries; // the game state's country array
    private static nint _seenState, _seenCountries;

    [ThreadStatic] private static int _threadShare, _threadGeneration;
    [ThreadStatic] private static bool _threadSlow;

    private static ReadOnlySpan<byte> Bytes(nint at, int length) => new((void*)at, length);
    private static bool Has(ReadOnlySpan<byte> code, ReadOnlySpan<byte> pattern) => code.IndexOf(pattern) >= 0;
    private static int Count(nint array) => *(int*)(array + 0xC);
    private static nint Mix(nint a, nint b) => (nint)((ulong)a ^ (ulong)b * 0x9E3779B97F4A7C15);

    // ---- where the sites are: read from the game's code ----

    /// <summary>
    /// Direct calls out of a function: (call site, target), in address order. Every <c>E8</c> is taken for a call, so
    /// one that is really part of another instruction is dropped: its target is no function start.
    /// </summary>
    private static List<(nint At, nint To)> Calls(Image game, nint function)
    {
        var (begin, end) = game.Function(function);
        var calls = new List<(nint, nint)>();
        var code = Bytes(begin, (int)(end - begin));
        for (var i = 0; i + 5 <= code.Length; i++)
        {
            if (code[i] != 0xE8) continue;
            var to = begin + i + 5 + MemoryMarshal.Read<int>(code[(i + 1)..]);
            if (to != 0 && game.Function(to).Begin == to) calls.Add((begin + i, to));
        }
        return calls;
    }

    /// <summary>
    /// The serial loop of a parallel-for driver, which runs a pair of items on a capture: the call after
    /// <c>lea rdx,[rbp+..]; mov rcx,rsi</c> in the driver's first 0x90 bytes.
    /// </summary>
    private static nint LoopOf(Image game, nint driver)
    {
        var code = Bytes(driver, 0x90);
        for (var i = 0x40; i + 15 <= 0x90; i++)
        {
            if (code[i] != 0x48 || code[i + 1] != 0x8D || code[i + 2] != 0x95 || code[i + 7] != 0x48 || code[i + 8] != 0x8B || code[i + 9] != 0xCE || code[i + 10] != 0xE8) continue;
            var loop = driver + i + 15 + MemoryMarshal.Read<int>(code[(i + 11)..]);
            if (loop != 0 && game.Function(loop).Begin == loop) return loop;
        }
        return 0;
    }

    /// <summary><c>lock xadd [reg],reg</c> somewhere in the code: a lambda taking from a cursor it shares with the other workers.</summary>
    private static bool TakesCursor(ReadOnlySpan<byte> code)
    {
        for (var i = 0; i + 3 <= code.Length; i++)
            if (code[i] == 0xF0 && (code[i + 1] == 0x0F && code[i + 2] == 0xC1 || i + 4 <= code.Length && (code[i + 1] & 0xF0) == 0x40 && code[i + 2] == 0x0F && code[i + 3] == 0xC1)) return true;
        return false;
    }

    private static bool LoadsContext(ReadOnlySpan<byte> code)
    {
        for (var i = 0; i + 4 <= code.Length; i++)
            if ((code[i] == 0x48 || code[i] == 0x4C) && code[i + 1] == 0x8B && (code[i + 2] & 0xC7) == 0x41 && code[i + 3] == 0x08) return true; // mov reg,[reg+8]
        return false;
    }

    /// <summary>
    /// Whether a worker lambda is handed the loop's context itself rather than the task holding it: it takes from the
    /// shared cursor before it ever loads anything from 8 bytes into its argument.
    /// </summary>
    private static bool HandedContext(ReadOnlySpan<byte> code)
    {
        for (var i = 0; i + 4 <= code.Length; i++)
        {
            if ((code[i] == 0x48 || code[i] == 0x4C) && code[i + 1] == 0x8B && (code[i + 2] & 0xC7) == 0x41 && code[i + 3] == 0x08) return false;
            if (code[i] == 0xF0 && (code[i + 1] == 0x0F && code[i + 2] == 0xC1 || i + 4 <= code.Length && (code[i + 1] & 0xF0) == 0x40 && code[i + 2] == 0x0F && code[i + 3] == 0xC1)) return true;
        }
        return false;
    }

    /// <summary>
    /// The worker lambda of a parallel-for driver. The driver submits the loop (a call late in it) to a spawn function,
    /// which hands the task system a functor: a vtable in the game's data whose third slot runs one item range.
    /// </summary>
    private static nint WorkerOf(Image game, nint driver)
    {
        var (begin, end) = game.Function(driver);
        if (begin != driver || end - driver < 0x200) return 0;
        var submit = Calls(game, driver).Where(c => c.At - driver is >= 0x1B0 and <= 0x210).Select(c => c.To)
            .FirstOrDefault(to => game.Function(to) is var (from, till) && from == to && till - to >= 0xD0);
        if (submit == 0) return 0;
        var spawn = Calls(game, submit).Where(c => c.At - submit >= 0xC0).Select(c => c.To)
            .FirstOrDefault(to => game.Function(to) is var (from, till) && from == to && till - to >= 0x20);
        if (spawn == 0) return 0;

        var code = Bytes(spawn, 0x100);
        for (var i = 0; i + 7 <= code.Length; i++)
        {
            if ((code[i] & 0xFB) != 0x48 || code[i + 1] != 0x8D || (code[i + 2] & 0xC7) != 0x05) continue; // lea reg,[rip+disp32]
            var vtable = spawn + i + 7 + MemoryMarshal.Read<int>(code[(i + 3)..]);
            if (vtable == 0 || !game.InData(vtable, 0x18)) continue;
            var worker = game.Pointer(vtable + 0x10);
            if (!game.InCode(worker, 9)) continue;
            var first = Bytes(worker, 9);
            if (first[0] == 0x48 && first[1] == 0x8B && first[2] == 0x49 && first[3] == 0x08 && first[4] == 0xE9) // mov rcx,[rcx+8]; jmp: a thunk onto the lambda
            {
                var target = worker + 9 + MemoryMarshal.Read<int>(first[5..]);
                var (targetFrom, targetTill) = game.Function(target);
                if (targetFrom != target || targetTill - target < 0x20) continue;
                if (TakesCursor(Bytes(target, (int)Math.Min(targetTill - target, 0x60)))) return target;
                continue;
            }
            var (from, till) = game.Function(worker);
            if (from != worker || till - worker < 0x20) continue;
            var body = Bytes(worker, (int)Math.Min(till - worker, 0x60));
            if (LoadsContext(body) && TakesCursor(body)) return worker;
        }
        return 0;
    }

    /// <summary>
    /// Where the sites are, read from the game's code: each driver through what it calls and what calls it, from the
    /// few byte shapes and strings that name them. A site that cannot be found is left out.
    /// </summary>
    internal static List<Site> Resolve(Image game)
    {
        var sites = new List<Site>();
        nint One(string pattern) => game.FindAll(pattern, 1)[0];
        nint Root(nint at) => game.Function(at).Begin;
        // The one function every call to this one comes from; 0 when there is none, or more than one.
        nint UniqueCaller(nint function)
        {
            var roots = game.Callers(function).Select(Root).Where(r => r != 0).Distinct().ToArray();
            return roots.Length == 1 ? roots[0] : 0;
        }
        void Add(Site site)
        {
            if (site.Driver == 0 || site.Worker == 0) return;
            site.Direct = HandedContext(Bytes(site.Worker, 0x60));
            sites.Add(site);
        }
        Site Make(string name, Kind kind, nint driver, nint loop) => new(name, kind) { Mixed = true, Driver = driver, Worker = WorkerOf(game, driver), Loop = loop };
        // A site that cannot be found (a shape the game does not have) is left out; the others are not held up by it.
        void Find(Action find)
        {
            try { find(); }
            catch (InvalidOperationException) { }
        }

        // ---- the AI updates: the driver with its own loop over the AI objects; the newer one is called right after it ----
        Find(() =>
        {
            var ai = new Site("AI update", Kind.Objects) { Virtual = 2 };
            ai.Driver = Root(One(Signatures.LptAiUpdate));
            ai.Worker = WorkerOf(game, ai.Driver);
            Add(ai);
            var aiCaller = UniqueCaller(ai.Driver);
            if (aiCaller == 0) return;
            var newer = new Site("AI update 3", Kind.Objects) { Virtual = 3 };
            var after = false;
            foreach (var (_, to) in Calls(game, aiCaller))
            {
                if (to == ai.Driver) { after = true; continue; }
                if (after && Has(Bytes(to + 0x50, 0x40), ThirdArgumentCall)) { newer.Driver = to; break; }
            }
            newer.Worker = WorkerOf(game, newer.Driver);
            Add(newer);
        });

        // ---- the country update: in the function named for it, after the name, the first called driver with a loop over countries ----
        Find(() =>
        {
            var hourlyRefs = game.References(HourlyName);
            if (hourlyRefs.Select(Root).Distinct().Count() != 1) return;
            var hourly = new Site("country update", Kind.Hourly);
            foreach (var (at, to) in Calls(game, Root(hourlyRefs[0])))
            {
                if (at < hourlyRefs[0]) continue; // the calls after the name
                var code = Bytes(to, 0x90);
                var loop = code.IndexOf(HourlyLoop);
                if (loop < 0) continue;
                hourly.Driver = to;
                hourly.Item = to + loop + HourlyLoop.Length + 4 + MemoryMarshal.Read<int>(code[(loop + HourlyLoop.Length)..]);
                break;
            }
            hourly.Worker = WorkerOf(game, hourly.Driver);
            Add(hourly);
        });

        // ---- the country update by day, and the country supply update: their serial functions name the drivers ----
        var day = new Site("country day", Kind.Countries);
        Find(() =>
        {
            var dayLoop = One(Signatures.LptCountryDaily);
            day.Loop = Root(dayLoop);
            day.Item = dayLoop + 36 + MemoryMarshal.Read<int>(Bytes(dayLoop + 32, 4));
            _countries = *(int*)(dayLoop + 23);
            day.Driver = UniqueCaller(day.Loop);
            day.Worker = WorkerOf(game, day.Driver);
            Add(day);
        });
        var countrySupply = new Site("country supply", Kind.CountrySlots);
        Find(() =>
        {
            // Of the two, the one whose slot update starts a struct at +0xA8 of its argument; its index lookup compares a pointer with null and loads [rbx].
            foreach (var supplyLoop in game.FindAll(Signatures.LptSupplyCountry, 2))
            {
                var lookup = supplyLoop + 33 + MemoryMarshal.Read<int>(Bytes(supplyLoop + 29, 4));
                var update = supplyLoop + 41 + MemoryMarshal.Read<int>(Bytes(supplyLoop + 37, 4));
                if (lookup == 0 || update == 0 || !Has(Bytes(lookup, 0x30), [0x48, 0x83, 0x39, 0x00]) || !Has(Bytes(lookup, 0x70), [0x48, 0x8B, 0x03]) || !Has(Bytes(update, 0xE0), [0x48, 0x8D, 0xA9, 0xA8, 0x00, 0x00, 0x00])) continue;
                (countrySupply.Loop, countrySupply.Item) = (Root(supplyLoop), update);
            }
            countrySupply.Driver = UniqueCaller(countrySupply.Loop);
            countrySupply.Worker = WorkerOf(game, countrySupply.Driver);
            Add(countrySupply);
        });

        // ---- the supply update: one driver after the other, told apart by their order and by what their loops call ----
        Find(() =>
        {
            var nonLocalRefs = game.References(NonLocalName);
            if (nonLocalRefs.Select(Root).Distinct().Count() != 1) return;
            Site? nonLocal = null;
            foreach (var loop in game.Callers(Root(nonLocalRefs[0])).Select(Root).Distinct())
            {
                var driver = UniqueCaller(loop);
                if (driver != 0 && LoopOf(game, driver) == loop && WorkerOf(game, driver) != 0) { nonLocal = Make("non-local routes", Kind.Nodes, driver, loop); break; }
            }
            if (nonLocal == null) return;
            Add(nonLocal);
            var update = UniqueCaller(nonLocal.Driver);
            if (update == 0) return;
            var calls = Calls(game, update);
            // Every driver called here that has a serial loop, in call order.
            var fors = calls.Select(c => (c.At, c.To, Loop: LoopOf(game, c.To))).Where(f => f.Loop != 0).ToList();
            var at = calls.First(c => c.To == nonLocal.Driver).At;

            // Right after the non-local routes: the scores, then the hubs.
            var scores = calls.Where(c => c.At - at >= 5 && c.At - at < 0x100).Select(c => (c.At, c.To, Loop: LoopOf(game, c.To)))
                .FirstOrDefault(f => f.Loop != 0 && WorkerOf(game, f.To) != 0);
            if (scores.To != 0)
            {
                Add(Make("supply scores", Kind.Scores, scores.To, scores.Loop));
                var i = fors.FindIndex(f => f.To == scores.To);
                if (i >= 0 && i + 1 < fors.Count) Add(Make("supply hubs", Kind.Nodes, fors[i + 1].To, fors[i + 1].Loop));
            }

            // Just before the routes: the driver whose loop rebuilds the railways, so calls the one caller of the route search.
            var searches = game.References(UnknownNodeName).Select(Root).Distinct().ToArray();
            var rebuild = searches.Length == 1 && game.Function(searches[0]).End - searches[0] > 0x1000 ? UniqueCaller(searches[0]) : 0;
            foreach (var f in fors.Where(f => f.At - at >= -0x200 && f.At + 5 <= at))
                if (rebuild != 0 && Calls(game, f.Loop).Any(c => c.To == rebuild)) { Add(Make("railways", Kind.Provinces, f.To, f.Loop)); break; }

            // The driver that copies a 32-byte capability: the provinces, and right after it their consumers.
            var provinces = fors.FindIndex(f => Has(Bytes(f.To + 0x80, 0x50), CapabilityCopy));
            if (provinces >= 0)
            {
                Add(Make("supply provinces", Kind.Provinces, fors[provinces].To, fors[provinces].Loop));
                if (provinces + 1 < fors.Count && Has(Bytes(fors[provinces + 1].Loop, 0x65), NodeStride)) Add(Make("supply consumers", Kind.Nodes, fors[provinces + 1].To, fors[provinces + 1].Loop));
            }

            // Right before the country supply update: the second country supply loop.
            var supplyAt = fors.FindIndex(f => f.To == countrySupply.Driver);
            if (supplyAt > 0) Add(Make("country supply 2", Kind.CountrySlots, fors[supplyAt - 1].To, fors[supplyAt - 1].Loop));
        });

        // ---- the active countries: in the function that asserts on them and on being the main thread, the first called driver with a loop ----
        Find(() =>
        {
            var mainThread = game.References(MainThreadName).Select(Root).ToHashSet();
            var active = new Site("active countries", Kind.Ranked);
            foreach (var function in game.References(ActiveName).Select(Root).Distinct())
            {
                if (!mainThread.Contains(function)) continue;
                foreach (var (_, to) in Calls(game, function))
                {
                    var loop = LoopOf(game, to);
                    if (loop == 0 || WorkerOf(game, to) == 0) continue;
                    (active.Driver, active.Loop, active.Worker) = (to, loop, WorkerOf(game, to));
                    break;
                }
                if (active.Driver != 0) break;
            }
            Add(active);
        });

        // ---- the second country update by day: in the function named for it, the first called driver after the name ----
        Find(() =>
        {
            var dayRefs = game.References(DayName);
            if (dayRefs.Select(Root).Distinct().Count() != 1) return;
            var second = new Site("country day 2", Kind.Countries) { Swapped = true };
            foreach (var (at, to) in Calls(game, Root(dayRefs[0])))
            {
                if (at < dayRefs[0] || at - dayRefs[0] >= 0x180) continue;
                var loop = LoopOf(game, to);
                if (loop == 0 || WorkerOf(game, to) == 0) continue;
                (second.Driver, second.Loop, second.Worker) = (to, loop, WorkerOf(game, to));
                break;
            }
            Add(second);
        });

        // ---- trade: the eligibility scan is a caller of the relation check; the scan's other caller is a worker lambda ----
        Find(() =>
        {
            var compares = One(Signatures.LptCanTrade);
            nint relation = 0;
            for (var back = 8; back <= 0x98 && relation == 0; back++)
                if (Bytes(compares - back, 8).SequenceEqual(RelationAnchor)) relation = Root(compares - back);
            if (relation == 0) return;
            // Call sites of the relation check with `F8 11 00 00` and `88 07 00 00` among their last 0x80 bytes: one function, the scan.
            var scans = new HashSet<nint>();
            foreach (var site in game.Callers(relation))
                if (Has(Bytes(site - 0x80, 0x80), [0xF8, 0x11, 0x00, 0x00]) && Has(Bytes(site - 0x80, 0x80), [0x88, 0x07, 0x00, 0x00])) scans.Add(Root(site));
            if (scans.Count != 1) return;
            var scan = scans.First();
            // The scan adds two counts and has an array resized right after: `add edx,esi; call`.
            if (!Calls(game, scan).Any(c => Bytes(c.At - 2, 2) is [0x03, 0xD6] or [0x01, 0xF2])) return;

            var partners = new Site("trade partners", Kind.Partners) { Mixed = true, Loop = scan };
            nint partnersCaller = 0;
            foreach (var site in game.Callers(scan))
            {
                var caller = Root(site);
                var driver = UniqueCaller(caller);
                if (driver != 0 && partners.Driver == 0) { partners.Driver = caller; partnersCaller = driver; }
                else if (partners.Worker == 0 && TakesCursor(Bytes(caller, 0x30))) partners.Worker = caller;
            }
            Add(partners);
            if (partnersCaller == 0 || partners.Driver == 0) return;
            // The next called driver with a loop: the offers.
            var offers = new Site("trade offers", Kind.Offers);
            var after = false;
            foreach (var (_, to) in Calls(game, partnersCaller))
            {
                if (!after) { after = to == partners.Driver; continue; }
                var loop = LoopOf(game, to);
                if (loop == 0 || WorkerOf(game, to) == 0) continue;
                (offers.Driver, offers.Loop, offers.Worker) = (to, loop, WorkerOf(game, to));
                break;
            }
            Add(offers);
        });
        return sites;
    }

    // ---- installing ----

    /// <summary>
    /// Finds the sites and hooks each on its own. With <paramref name="steal"/>, every worker first works through a
    /// share planned for it, then takes from the others; else the fast workers take off the head of the ranking and
    /// the slow ones off its tail.
    /// </summary>
    internal static void Install(bool steal, Logger log)
    {
        Part.Try(log, "the parallel-for plan", () =>
        {
            if (!Instructions.HasClock) throw new InvalidOperationException("the time stamp counter cannot be read");
            Sites.Clear(); // a reload installs everything again
            foreach (var site in Resolve(Image.Game))
            {
                site.Schedule.Taking = steal ? Lpt.Mode.StealFromShares : Lpt.Mode.BothEnds;
                try
                {
                    site.WorkerHook = Patches.Hook<WorkerFn>(site.Worker, task => Work(site, task));
                    site.DriverHook = Patches.Hook<DriverFn>(site.Driver, (range, capture, manager, dependency, debug) => Drive(site, range, capture, manager, dependency, debug));
                    Sites.Add(site);
                }
                catch (Exception) { site.WorkerHook?.Disable(); }
            }
            if (Sites.Count == 0) throw new InvalidOperationException("no parallel-for fits");
            Sync(PoolSplit());
            MainThread.Every(TimeSpan.FromSeconds(1), Watch); // a new game forgets what items cost
            log.Info($"parallel-for plan: {Sites.Count} sites{(steal ? ", shares to take from first" : "")}");
        });
    }

    /// <summary>
    /// The driver: a loop over [0, count) of at least nine items, in more than one piece and not a nested one, is
    /// ranked here; then the game runs it, and its workers take the items in that order.
    /// </summary>
    private static void Drive(Site site, nint range, nint capture, nint manager, nint dependency, nint debug)
    {
        var planned = false;
        var empty = site.Kind == Kind.Partners && (range == 0 || *(int*)(range + 0x0C) == *(int*)(range + 0x10));
        if (!empty && range != 0 && capture != 0 && *(int*)(range + 0x0C) == 0 && *(int*)(range + 0x1C) != 3 && *(int*)(range + 0x14) > 1
            && *(int*)(range + 0x10) is >= Lpt.MinItems and <= Lpt.MaxItems)
        {
            var count = *(int*)(range + 0x10);
            var keys = stackalloc nint[count];
            if (Rank(site, capture, count, keys, out var token))
            {
                Refresh(site);
                planned = site.Schedule.Begin(count, token, keys);
            }
        }
        if (!planned)
        {
            site.DriverHook!.OriginalFunction(range, capture, manager, dependency, debug);
            return;
        }
        try { site.DriverHook!.OriginalFunction(range, capture, manager, dependency, debug); }
        finally { site.Schedule.End(); }
    }

    /// <summary>
    /// A worker's lambda. A task of the loop planned here takes items until none is left for its worker, each timed
    /// for the ranking of the next loop; any other task runs the game's own lambda.
    /// </summary>
    private static void Work(Site site, nint task)
    {
        var context = site.Direct ? task : *(nint*)(task + 8);
        var first = *(nint*)(context + 0x28);
        var token = site.Mixed ? Mix(first, *(nint*)(context + 0x30)) : first;
        if (*(int*)(context + 0x14) != 0 || !site.Schedule.IsRunning(*(int*)(context + 0x18), token))
        {
            site.WorkerHook!.OriginalFunction(task);
            return;
        }
        var slow = TaskThreads.OnSlowCore;
        var speed = slow ? Speeds.Now : Lpt.FullSpeed;
        var steal = site.Schedule.Taking == Lpt.Mode.StealFromShares;
        for (; ; )
        {
            var place = site.Schedule.Take(steal ? Share(slow) : 0, slow);
            if (place < 0) return;
            var started = Instructions.Now();
            Run(site, context, site.Schedule.ItemAt(place));
            var cycles = Instructions.Now() - started;
            site.Schedule.Took(place, cycles, speed);
            if (slow) Speeds.Measure(site.Schedule.Estimated(place), cycles);
        }
    }

    /// <summary>
    /// The items of the loop, by key, and the token its workers know it by: read from the capture the game built
    /// for the loop. False when the capture does not hold what this site goes by.
    /// </summary>
    private static bool Rank(Site site, nint capture, int count, nint* keys, out nint token)
    {
        token = 0;
        nint array, list, system;
        switch (site.Kind)
        {
            case Kind.Objects:
            case Kind.Hourly:
            case Kind.Offers:
                array = *(nint*)capture;
                if (array == 0 || Count(array) < count) return false;
                var items = *(nint*)array;
                if (site.Kind != Kind.Offers && items == 0) return false;
                for (var i = 0; i < count; i++) keys[i] = site.Kind == Kind.Offers ? *(nint*)(items + i * 24 + 0x10) : *(nint*)(items + i * 8);
                token = array;
                return true;

            case Kind.Ranked:
                array = *(nint*)capture; // the ranking struct, then its pointer array
                if (array == 0 || (items = *(nint*)*(nint*)array) == 0 || Count(*(nint*)array) < count) return false;
                for (var i = 0; i < count; i++) keys[i] = *(nint*)(items + i * 8);
                token = array;
                return true;

            case Kind.Partners:
                array = *(nint*)capture;
                system = *(nint*)(capture + 8);
                if (array == 0 || system == 0 || (items = *(nint*)array) == 0 || Count(array) < count) return false;
                for (var i = 0; i < count; i++) keys[i] = *(nint*)(items + i * 8);
                token = Mix(array, system);
                return true;

            case Kind.Countries:
                array = *(nint*)capture; // the plan: an index array and the game state
                if (array == 0 || _countries == 0) return false;
                var indices = *(nint*)(array + (site.Swapped ? 0x10 : 0));
                var state = *(nint*)(array + (site.Swapped ? 0 : 8));
                if (indices == 0 || state == 0 || Count(indices) < count) return false;
                var index = (int*)*(nint*)indices;
                var countries = *(nint*)(state + _countries);
                var countryCount = *(int*)(state + _countries + 0xC);
                if (index == null || countries == 0 || countryCount <= 0) return false;
                for (var i = 0; i < count; i++)
                {
                    var country = index[i];
                    if (country < 0 || country >= countryCount) return false;
                    keys[i] = *(nint*)(countries + country * 8);
                }
                token = array;
                return true;

            default: // CountrySlots, Nodes, Provinces and Scores: an index list, and the supply system behind it
                list = *(nint*)capture;
                system = *(nint*)(capture + 8);
                if (list == 0 || system == 0 || Count(list) < count) return false;
                var records = *(nint*)list;
                if (records == 0) return false;
                token = Mix(list, system);
                if (site.Kind == Kind.Scores)
                {
                    for (var i = 0; i < count; i++) keys[i] = records + i * 0xD8;
                    return true;
                }
                var entries = (int*)records;
                if (site.Kind == Kind.Provinces)
                {
                    for (var i = 0; i < count; i++) keys[i] = (nint)((uint)entries[i] + 1);
                    return true;
                }
                if (site.Kind == Kind.Nodes)
                {
                    var nodes = *(nint*)(system + 0x120);
                    if (nodes == 0) return false;
                    for (var i = 0; i < count; i++) keys[i] = (nint)(nodes + (long)(uint)entries[i] * 0x320);
                    return true;
                }
                var slots = *(nint*)(system + 0x108);
                var slotCount = *(int*)(system + 0x114);
                if (slots == 0 || slotCount <= 0) return false;
                for (var i = 0; i < count; i++)
                {
                    var slot = entries[i];
                    if (slot < 0 || slot >= slotCount) return false;
                    keys[i] = *(nint*)(slots + slot * 8);
                }
                return true;
        }
    }

    /// <summary>Runs item number <paramref name="index"/> of the loop the context belongs to, as the game's own code does.</summary>
    private static void Run(Site site, nint context, int number)
    {
        nint item;
        switch (site.Kind)
        {
            case Kind.Objects:
            case Kind.Hourly:
                // The capture's pointer array (the token), then the object at number.
                item = *(nint*)(*(nint*)*(nint*)(context + 0x28) + number * 8);
                if (site.Virtual >= 0) ((delegate* unmanaged<nint, void>)*(nint*)(*(nint*)item + 8 * site.Virtual))(item);
                else ((delegate* unmanaged<nint, int, void>)site.Item)(item, *(int*)(context + 0x30));
                return;
            case Kind.Countries:
                // The plan: an index array and the game state; the country the index at number names.
                var plan = *(nint*)(context + 0x28);
                var indices = (int*)*(nint*)(plan + (site.Swapped ? 0x10 : 0));
                var state = *(nint*)(plan + (site.Swapped ? 0 : 8));
                item = *(nint*)(*(nint*)(state + _countries) + indices[number] * 8);
                ((delegate* unmanaged<nint, void>)site.Item)(item);
                return;
            case Kind.CountrySlots:
                // The supply system's slot the index at number names.
                var system = *(nint*)(context + 0x30);
                var entries = (int*)*(nint*)(context + 0x28);
                item = *(nint*)(*(nint*)(system + 0x108) + entries[number] * 8);
                if (item != 0) ((delegate* unmanaged<nint, void>)site.Item)(item);
                return;
            default: // the serial loop over the pair [number, number + 1), on the capture the context holds
                var pair = stackalloc int[2];
                (pair[0], pair[1]) = (number, number + 1);
                ((delegate* unmanaged<nint, int*, void>)site.Loop)(context + 0x28, pair);
                return;
        }
    }

    // ---- which share is a worker's ----

    /// <summary>
    /// The shares the workers are dealt: one more fast share than there are fast workers (the loop's own thread
    /// counts as one), and on a CPU with slow cores as many slow shares as there are slow workers.
    /// </summary>
    private static (int Fast, int Slow) PoolSplit()
    {
        var total = TaskThreads.ClampedNormalWorkers > 0 ? TaskThreads.ClampedNormalWorkers : Math.Max(TaskThreads.AutomaticNormalCap(Cpu.Info), 2);
        if (!TaskThreads.SplitWorkers) return (Math.Clamp(total + 1, 1, Lpt.MaxWorkers), 0);
        var fast = Math.Min(total, Math.Max(TaskThreads.SteeredFastSlots, 1));
        var shares = Math.Clamp(fast + 1, 1, Lpt.MaxWorkers);
        return (shares, Math.Min(total > fast ? total - fast : 0, Lpt.MaxWorkers - shares));
    }

    private static void Sync((int Fast, int Slow) split)
    {
        var fast = Math.Clamp(split.Fast, 1, Lpt.MaxWorkers);
        var slow = Math.Min(split.Slow, Lpt.MaxWorkers - fast);
        if (Volatile.Read(ref _fastShares) != fast || Volatile.Read(ref _slowShares) != slow)
        {
            Volatile.Write(ref _fastShares, fast);
            Volatile.Write(ref _slowShares, slow);
            Interlocked.Increment(ref _generation); // the shares are dealt anew: every thread's share is forgotten
        }
        foreach (var site in Sites) site.Schedule.Layout((uint)fast, (uint)slow, Speeds.Now);
    }

    private static void Refresh(Site site)
    {
        var split = PoolSplit();
        var fast = Math.Clamp(split.Fast, 1, Lpt.MaxWorkers);
        var slow = Math.Min(split.Slow, Lpt.MaxWorkers - fast);
        if (fast != Volatile.Read(ref _fastShares) || slow != Volatile.Read(ref _slowShares)) Sync((fast, slow));
        else site.Schedule.Layout((uint)fast, (uint)slow, Speeds.Now);
    }

    /// <summary>Which share this thread works through: the fast workers take turns on the fast shares, the slow ones on the slow ones.</summary>
    private static int Share(bool slow)
    {
        var generation = Volatile.Read(ref _generation);
        if (_threadGeneration == 0 || _threadSlow != slow || _threadGeneration != generation)
        {
            var expected = Volatile.Read(ref _resetGeneration);
            if (expected != generation && Interlocked.CompareExchange(ref _resetGeneration, generation, expected) == expected)
            {
                Volatile.Write(ref _nextFast, 0);
                Volatile.Write(ref _nextSlow, 0);
            }
            _threadSlow = slow;
            _threadGeneration = generation;
            var fast = Math.Max(Volatile.Read(ref _fastShares), 1);
            var slowShares = Volatile.Read(ref _slowShares);
            _threadShare = !slow || slowShares == 0 ? (int)((uint)Interlocked.Increment(ref _nextFast) - 1) % fast : fast + (int)((uint)Interlocked.Increment(ref _nextSlow) - 1) % slowShares;
        }
        return _threadShare;
    }

    // ---- a new game ----

    /// <summary>
    /// Another game state, the state first seen, or its country array replaced: the items of the loop before cost
    /// nothing now. Also when the game state is gone.
    /// </summary>
    private static void Watch()
    {
        var state = Game.State;
        var countries = state != 0 && _countries != 0 ? *(nint*)(state + _countries) : 0;
        var seenState = _seenState;
        var seenCountries = _seenCountries;
        _seenState = state;
        _seenCountries = countries;
        if (state == 0 ? seenState != 0 : seenState != state || countries != 0 && seenCountries != countries)
            foreach (var site in Sites) site.Schedule.Forget();
    }
}
