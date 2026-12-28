using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// When the theatre bundle may be opened, on made-up counters; and the counters as the installed game's EndBundle
/// lowers and BeginBundle raises them.
/// </summary>
public unsafe class TheatreBatchTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [Fact]
    public void ABundleIsOpenedOnTheMainThreadWithTheGameStateAndBothCountersInRangeAndUnlocked()
    {
        var memory = (nint)NativeMemory.AllocZeroed(0x100);
        try
        {
            var state = memory + 0x40;
            *(nint*)(memory + 0x20) = state;                       // the slot holding the game state
            TheatreBatch.GameState = memory + 0x20;
            TheatreBatch.MainThread = Kernel.GetCurrentThreadId();
            TheatreBatch.Bundle = new TheatreBatch.Counters(memory, memory + 0x10);
            TheatreBatch.InEnd = false;
            var thread = Kernel.GetCurrentThreadId();
            Assert.True(TheatreBatch.CanEnter(thread));

            *(int*)memory = 3;                                      // bundles already open
            Assert.True(TheatreBatch.CanEnter(thread));
            *(int*)memory = -1;
            Assert.False(TheatreBatch.CanEnter(thread));
            *(int*)memory = 4096;
            Assert.True(TheatreBatch.CanEnter(thread));
            *(int*)memory = 4097;
            Assert.False(TheatreBatch.CanEnter(thread));
            *(int*)memory = 0;
            *(int*)(memory + 0x10) = 4097;
            Assert.False(TheatreBatch.CanEnter((uint)(memory + 0x10))); // the wrong thread
            Assert.False(TheatreBatch.CanEnter(thread));            // and the second counter out of range
            *(int*)(memory + 0x10) = 0;
            *(byte*)(memory + 5) = 1;                               // the manager is locked
            Assert.False(TheatreBatch.CanEnter(thread));
            *(byte*)(memory + 5) = 0;
            *(byte*)(memory + 0x15) = 1;
            Assert.False(TheatreBatch.CanEnter(thread));
            *(byte*)(memory + 0x15) = 0;
            Assert.True(TheatreBatch.CanEnter(thread));

            TheatreBatch.InEnd = true;                              // inside EndBundle
            Assert.False(TheatreBatch.CanEnter(thread));
            TheatreBatch.InEnd = false;
            *(nint*)(memory + 0x20) = 0;                            // no game state
            Assert.False(TheatreBatch.CanEnter(thread));
            *(nint*)(memory + 0x20) = state;
            TheatreBatch.GameState = 0;
            Assert.False(TheatreBatch.CanEnter(thread));
            TheatreBatch.GameState = memory + 0x20;
            TheatreBatch.MainThread = 0;                            // no main thread known
            Assert.False(TheatreBatch.CanEnter(thread));
            TheatreBatch.MainThread = thread;
            Assert.True(TheatreBatch.CanEnter(thread));
        }
        finally { NativeMemory.Free((void*)memory); }
    }

    [Fact]
    public void TheCountersAreTheOnesTheGamesEndBundleLowersAndBeginBundleRaises()
    {
        var image = Game.Value;
        var begin = image.FindAll(Performance.Signatures.TheatreBeginBundle)[0];
        var end = image.FindAll(Performance.Signatures.TheatreEndBundle)[0];
        Assert.Equal(begin, image.Function(begin).Begin);
        Assert.Equal(end, image.Function(end).Begin);
        var counters = TheatreBatch.Read(begin, end);
        Assert.True(image.InData(counters.First, 8) && image.InData(counters.Second, 8), "the theatre manager's counters are not in the game's data");
        Assert.Equal(0x70, counters.Second - counters.First);
        // Two sibling functions start like the event's; with the scope it names, the pattern is its alone.
        var evt = image.FindAll(Performance.Signatures.EventExecImmediate, 1, "immediate");
        Assert.Single(evt);
        Assert.Equal(evt[0], image.Function(evt[0]).Begin);
    }

    [Fact]
    public void WhatAScopeKeepsRunsOnceWhenTheOutermostOneEndsOrWhenAskedForBefore()
    {
        var defer = new TheatreBatch.Defer();
        var runs = 0;
        void Work() => runs++;

        Assert.False(defer.Keep());                                    // outside every scope: the asker does it at once
        defer.Leave(Work);                                             // nothing to close
        Assert.False(defer.Flush(Work));                               // nothing kept

        defer.Enter();
        Assert.True(defer.Keep());                                     // the first ask inside a scope is kept
        Assert.True(defer.Keep());                                     // and the rest with it
        defer.Enter();
        Assert.True(defer.Keep());
        Assert.Equal(0, runs);
        defer.Leave(Work);                                             // the inner scope ends: still kept
        Assert.Equal(0, runs);
        Assert.True(defer.Flush(Work));                                // asked for before the end: the on-actions, a bundle's end
        Assert.Equal(1, runs);
        Assert.False(defer.Flush(Work));
        Assert.True(defer.Keep());
        defer.Leave(Work);                                             // the outermost scope ends: it runs now, once
        Assert.Equal(2, runs);
        defer.Leave(Work);
        Assert.Equal(2, runs);

        // Asked for while the kept work runs: done at once, and nothing is kept for later.
        defer.Enter();
        defer.Keep();
        defer.Flush(() => { runs++; if (!defer.Keep()) runs++; });
        Assert.Equal(4, runs);
        Assert.False(defer.Flush(Work));
        defer.Leave(Work);
        Assert.Equal(4, runs);

        // The work throwing leaves the thread able to keep again.
        defer.Enter();
        defer.Keep();
        Assert.Throws<InvalidOperationException>(() => defer.Flush(() => throw new InvalidOperationException()));
        Assert.True(defer.Keep());
        defer.Leave(Work);
        Assert.Equal(5, runs);
    }

    [Fact]
    public void TheRebuildIsWhatAProvincesNewControllerAsksForAndTheTreatyFiresTheOnActions()
    {
        var image = Game.Value;
        var rebuild = image.FindAll(Performance.Signatures.EnemiesRebuildDirty)[0];
        var treaty = image.FindAll(Performance.Signatures.PeaceApplyTreaty)[0];
        Assert.Equal(rebuild, image.Function(rebuild).Begin);
        Assert.Equal(treaty, image.Function(treaty).Begin);
        TheatreBatch.Applies(treaty, image.FindAll(Performance.Signatures.PeaceOnActions)[0]);
        // CState::SetController asks CProvince::SetController for the province, which asks the rebuild: so one of the rebuild's callers is called from the state's.
        var (begin, end) = image.Function(image.FindAll(Performance.Signatures.StateSetController)[0]);
        Assert.Contains(image.Callers(rebuild).Select(site => image.Function(site).Begin).Distinct(), setter => image.Callers(setter).Any(site => site >= begin && site < end));
    }
}
