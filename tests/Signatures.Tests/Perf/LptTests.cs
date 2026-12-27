using Performance;
using HOI4ModLoader;

namespace Signatures.Tests.Perf;

/// <summary>
/// The parallel-for plan: where its 16 sites are in the installed game, and the decisions of the schedule on made-up
/// items: what an item cost, when a slow worker waits, that every item is taken exactly once, and in what order.
/// </summary>
public unsafe class LptTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [Fact]
    public void EveryParallelForIsWhereTheGameHasIt()
    {
        var game = Game.Value;
        var found = ParallelFor.Resolve(game).ToDictionary(s => s.Name, s => s);
        (string Name, int Driver, int Worker, int Loop, int Item)[] expected =        [
            ("AI update", 0x1CDDC0, 0x20D010, 0, 0),
            ("AI update 3", 0x1CE030, 0x20D0A0, 0, 0),
            ("country update", 0x1CEE90, 0x20D4F0, 0, 0x746FD0),
            ("country day", 0x1D0D90, 0x20DC60, 0x1DE450, 0x74ED40),
            ("country day 2", 0x1CFF50, 0x20D880, 0x1DE210, 0),
            ("active countries", 0xCA22D0, 0xCC7E90, 0xCAA750, 0),
            ("country supply", 0xF3BD20, 0xF52780, 0xF467D0, 0x12C5620),
            ("country supply 2", 0xF3BAC0, 0xF526E0, 0xF46770, 0),
            ("non-local routes", 0xF3AED0, 0xF52390, 0xF46530, 0),
            ("supply provinces", 0xF3A7B0, 0xF52130, 0xF461E0, 0),
            ("supply consumers", 0xF3B390, 0xF524F0, 0xF46610, 0),
            ("railways", 0xF3AA10, 0xF46020, 0xF46340, 0),
            ("supply scores", 0xF3BF80, 0xF52820, 0xF46830, 0),
            ("supply hubs", 0xF3B130, 0xF52440, 0xF465A0, 0),
            ("trade partners", 0x1CFCF0, 0x20D810, 0x1DDE70, 0),
            ("trade offers", 0x1CF5D0, 0x20D610, 0x1DF2E0, 0),
        ];
        Assert.Equal(expected.Select(e => e.Name).Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, driver, worker, loop, item) in expected)
        {
            var site = found[name];
            Near($"{name} driver", driver, Rva(site.Driver));
            Near($"{name} worker", worker, Rva(site.Worker));
            Near($"{name} loop", loop, Rva(site.Loop));
            Near($"{name} item", item, Rva(site.Item));
        }
        // Only the railways' lambda is handed the loop's context itself; the others get the task that holds it.
        Assert.Equal(["railways"], found.Values.Where(s => s.Direct).Select(s => s.Name).ToArray());
        // Every function the sites call into is a function of the game.
        foreach (var site in found.Values)
            foreach (var at in new[] { site.Driver, site.Worker, site.Loop, site.Item })
                if (at != 0) Assert.Equal(at, game.Function(at).Begin);
    }

    private long Rva(nint at) => at == 0 ? 0 : at - Game.Value.Base;
    private static void Near(string what, long expected, long found) => Assert.True(expected == found, $"{what}: expected {expected:X}, found {found:X}");

    [Fact]
    public void AFunctionSplitInChainedPartsCountsAsOne()
    {
        var game = Game.Value;
        // The trade partners' worker lambda: its .pdata entry ends after 0x1C bytes; the rest is a part chained to it.
        var (begin, end) = game.Function(game.Base + 0x20D810);
        Assert.Equal(game.Base + 0x20D810, begin);
        Assert.Equal(0x1C, end - begin);
        Assert.Equal(game.Base + 0x20D810, game.Function(game.Base + 0x20D82C).Begin); // the chained part: the same function
    }

    [Fact]
    public void CallersAndReferencesFindWhatTheCodeSays()
    {
        var game = Game.Value;
        Assert.Equal(1, game.Callers(game.Base + 0x1DDE70).Count(a => game.Function(a).Begin == game.Base + 0x1CFCF0));
        var references = game.References("country.daily_parallel");
        Assert.Equal(game.Base + 0x1EB200, game.Function(references[0]).Begin);
        Assert.Empty(game.References("no such string is in the game"));
    }

    // ---- what an item cost before ----

    [Fact]
    public void TheFirstSampleIsTheCostOfANewItem()
    {
        var costs = new Lpt.Costs();
        costs.Learn(0x1000, 8000);
        costs.Of(0x1000, out var cost, out var spread);
        Assert.Equal(8000u, cost);
        Assert.Equal(0u, spread);
        costs.Of(0x2000, out cost, out _);
        Assert.Equal(0u, cost); // never seen
    }

    [Fact]
    public void ASampleMovesTheAverageAnEighthAndSetsTheSpread()
    {
        var costs = new Lpt.Costs();
        costs.Learn(0x1000, 8000);
        costs.Learn(0x1000, 16000);
        costs.Of(0x1000, out var cost, out var spread);
        Assert.Equal(9000u, cost);
        Assert.Equal(1000u, spread);
    }

    [Fact]
    public void ThreeFarSamplesOnOneSideReplaceTheAverage()
    {
        var costs = new Lpt.Costs();
        costs.Learn(0x1000, 8000);
        costs.Learn(0x1000, 16000);
        costs.Learn(0x1000, 16000);
        costs.Of(0x1000, out var cost, out var spread);
        Assert.Equal(9875u, cost); // still an average
        costs.Learn(0x1000, 16000);
        costs.Of(0x1000, out cost, out spread);
        Assert.Equal(16000u, cost); // replaced
        Assert.Equal(2000u, spread);
    }

    [Fact]
    public void ASmallSampleCannotPullTheAverageBelowAQuarter()
    {
        var costs = new Lpt.Costs();
        costs.Learn(0x1000, 8000);
        costs.Learn(0x1000, 100);
        costs.Of(0x1000, out var cost, out _);
        Assert.Equal(7250u, cost); // 100 counts as 2000
    }

    [Fact]
    public void ASampleFromASlowCoreIsScaledToAFastOne()
    {
        var costs = new Lpt.Costs();
        costs.Learn(0x1000, 8000, 128);
        costs.Of(0x1000, out var cost, out _);
        Assert.Equal(4000u, cost);
    }

    // ---- when a slow worker takes an item ----

    [Fact]
    public void ASlowWorkerTakesOnlyWhatWouldNotHoldUpTheLoop()
    {
        // Four fast workers, 4096 cycles left: together they need 1024; a slow core (159) gets an item up to 636 cycles.
        Assert.True(Lpt.Fits(400, 0, 4096, 159, 4, 0));
        Assert.False(Lpt.Fits(2000, 0, 4096, 159, 4, 0));
        Assert.True(Lpt.Fits(2000, 0, 0, 159, 4, 0)); // nothing left to wait for
        Assert.True(Lpt.Fits(0, 0, 4096, 159, 4, 0)); // an item never seen
    }

    // ---- the schedule ----

    private static void TakeEverything(Lpt schedule, int count, nint token, int workers, int slowWorkers)
    {
        var taken = new int[count];
        var threads = new List<Thread>();
        for (var worker = 0; worker < workers; worker++)
        {
            var slow = worker >= workers - slowWorkers;
            var share = worker;
            threads.Add(new Thread(() =>
            {
                for (var place = schedule.Take(share, slow); place >= 0; place = schedule.Take(share, slow)) Interlocked.Increment(ref taken[schedule.ItemAt(place)]);
            }));
        }
        foreach (var thread in threads) thread.Start();
        foreach (var thread in threads) thread.Join();
        Assert.All(taken, t => Assert.Equal(1, t));
        nint* spare = stackalloc nint[count];
        Assert.False(schedule.Begin(count, token, spare)); // still running: a second loop in the same site is not planned
        schedule.End();
    }

    [Fact]
    public void WithSharesEveryItemIsTakenExactlyOnce()
    {
        var schedule = new Lpt();
        schedule.Layout(3, 2, 159);
        schedule.Taking = Lpt.Mode.StealFromShares;
        var keys = new nint[200];
        for (var i = 0; i < keys.Length; i++) keys[i] = 0x1000 + i * 64;
        fixed (nint* first = keys) Assert.True(schedule.Begin(keys.Length, 0xABC, first));
        TakeEverything(schedule, keys.Length, 0xABC, 5, 2);
    }

    [Fact]
    public void OffBothEndsEveryItemIsTakenExactlyOnce()
    {
        var schedule = new Lpt();
        schedule.Layout(3, 2, 159);
        schedule.Taking = Lpt.Mode.BothEnds;
        var keys = new nint[50];
        for (var i = 0; i < keys.Length; i++) keys[i] = 0x1000 + i * 64;
        fixed (nint* first = keys) Assert.True(schedule.Begin(keys.Length, 0xABC, first));
        Assert.False(schedule.IsRunning(51, 0xABC)); // another loop's task is not this one's
        TakeEverything(schedule, keys.Length, 0xABC, 5, 2);
    }

    [Fact]
    public void ACostlyItemIsRankedFirstTheNextTime()
    {
        var schedule = new Lpt();
        schedule.Layout(3, 0, 159);
        var keys = new nint[12];
        for (var i = 0; i < keys.Length; i++) keys[i] = 0x1000 + i * 64;
        fixed (nint* first = keys)
        {
            // The first loop: item i took (i + 1) * 1000 cycles.
            Assert.True(schedule.Begin(keys.Length, 1, first));
            for (var place = 0; place < keys.Length; place++) { Assert.Equal(place, schedule.ItemAt(place)); schedule.Took(place, (ulong)(place + 1) * 1000, Lpt.FullSpeed); }
            schedule.End();
            // The second: the same keys, ranked costliest first.
            Assert.True(schedule.Begin(keys.Length, 2, first));
            for (var place = 0; place < keys.Length; place++) Assert.Equal(keys.Length - 1 - place, schedule.ItemAt(place));
            Assert.Equal(1000u, schedule.Estimated(keys.Length - 1)); // the cheapest, at the tail
            schedule.End();
        }
    }

    [Fact]
    public void ALoopTooSmallIsNotPlanned()
    {
        var schedule = new Lpt();
        schedule.Layout(3, 0, 159);
        var keys = new nint[8];
        fixed (nint* first = keys) Assert.False(schedule.Begin(keys.Length, 1, first));
    }

    [Fact]
    public void TheSlowCoresSpeedIsLearnedASixteenthAtATime()
    {
        var speeds = new Lpt.SlowCoreSpeed();
        Assert.Equal(159u, speeds.Now);
        speeds.Measure(8000, 10000); // 8000 cycles as on a fast core took 10000: 204
        Assert.Equal(162u, speeds.Now);
        speeds.Measure(100, 1000); // too small to tell
        Assert.Equal(162u, speeds.Now);
    }
}
