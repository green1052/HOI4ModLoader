using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The trade coalescer's list on paper: asks wait only inside a loop and the offsite building's effect, once per state, and run once when the outermost loop ends.</summary>
public class TradeCoalescerTests
{
    private static nint P(int i) => (nint)(0x11110000L + i * 0x1100000L);
    private readonly List<nint> _order = [];
    private void Run(nint state) => _order.Add(state);

    // The reference's own test: outside the effect an ask runs at once; inside, five asks for three states wait; after it the next ask runs them first, then itself.
    [Fact]
    public void AsksWaitInsideTheEffectAndRunOnceAtTheNextAsk()
    {
        var (a, b, c, d) = (P(1), P(2), P(3), P(4));
        var q = new TradeCoalescer.Queue { Depth = 1 };
        q.Ask(d, Run);
        Assert.Equal([d], _order.ToArray());
        _order.Clear();

        q.Offsite++;
        q.Ask(a, Run); q.Ask(b, Run); q.Ask(a, Run); q.Ask(c, Run); q.Ask(b, Run);
        q.Offsite--;
        Assert.Empty(_order);
        Assert.Equal(3, q.Count);

        q.Ask(d, Run);
        Assert.Equal([a, b, c, d], _order.ToArray());
        Assert.Equal(0, q.Count);
    }

    [Fact]
    public void NothingWaitsOutsideALoopOrTheEffect()
    {
        var q = new TradeCoalescer.Queue();
        q.Ask(P(1), Run);
        q.Offsite++;
        q.Ask(P(2), Run);
        q.Offsite--;
        q.Depth++;
        q.Ask(P(3), Run);
        q.Depth = 0;
        Assert.Equal([P(1), P(2), P(3)], _order.ToArray());
        Assert.Equal(0, q.Count);
    }

    [Fact]
    public void OnlyTheOutermostLoopsLeavingRunsTheList()
    {
        var q = new TradeCoalescer.Queue();
        q.Depth++;
        q.Offsite++;
        q.Ask(P(1), Run);
        q.Offsite--;
        q.Depth++;
        q.Offsite++;
        q.Ask(P(2), Run);
        q.Offsite--;
        Assert.Equal(2, q.Count);
        q.Leave(normally: true, Run);
        Assert.Equal(1, q.Depth);
        Assert.Empty(_order);
        q.Leave(normally: true, Run);
        Assert.Equal(0, q.Depth);
        Assert.Equal([P(1), P(2)], _order.ToArray());
    }

    [Fact]
    public void ALoopEndingByAnExceptionDropsItsList()
    {
        var q = new TradeCoalescer.Queue { Depth = 1, Offsite = 1 };
        q.Ask(P(1), Run);
        q.Ask(P(2), Run);
        q.Offsite = 0;
        q.Leave(normally: false, Run);
        Assert.Empty(_order);
        Assert.Equal(0, q.Count);
        Assert.Equal(0, q.Depth);
    }

    [Fact]
    public void TheSixtyFifthStateRunsTheOthersFirst()
    {
        var q = new TradeCoalescer.Queue { Depth = 1, Offsite = 1 };
        for (var i = 0; i < TradeCoalescer.Queue.Capacity; i++) q.Ask(P(i), Run);
        Assert.Equal(TradeCoalescer.Queue.Capacity, q.Count);
        Assert.Empty(_order);
        q.Ask(P(100), Run);
        Assert.Equal(TradeCoalescer.Queue.Capacity, _order.Count);
        Assert.Equal(P(0), _order[0]);
        Assert.Equal(P(TradeCoalescer.Queue.Capacity - 1), _order[^1]);
        Assert.Equal(1, q.Count);
        q.Offsite = 0;
        q.Leave(normally: true, Run);
        Assert.Equal(P(100), _order[^1]);
    }

    [Fact]
    public void AnAskMadeWhileTheListRunsRunsAtOnce()
    {
        var q = new TradeCoalescer.Queue { Depth = 1, Offsite = 1 };
        var (a, b) = (P(1), P(2));
        q.Ask(a, Run);
        q.Offsite = 0;
        q.Flush(s =>
        {
            _order.Add(s);
            q.Ask(b, Run);
        });
        Assert.Equal([a, b], _order.ToArray());
        Assert.Equal(0, q.Count);
        q.Flush(_ => Assert.Fail("nothing waits"));
    }

    [Fact]
    public void ANullStateIsAskedForAsItIs()
    {
        var q = new TradeCoalescer.Queue { Depth = 1, Offsite = 1 };
        q.Ask(0, Run);
        Assert.Equal([(nint)0], _order.ToArray());
    }

    [Fact]
    public unsafe void TheOffsiteBuildingIsKnownByItsVtableOrItsOwnExecution()
    {
        var run = unchecked((nint)0x1404AEF60);
        var own = new nint[20];
        var derived = new nint[20];
        var other = new nint[20];
        own[TradeCoalescer.Own] = derived[TradeCoalescer.Own] = run;
        other[TradeCoalescer.Own] = run + 1;
        fixed (nint* ownTable = own)
        fixed (nint* derivedTable = derived)
        fixed (nint* otherTable = other)
        {
            nint ownObject = (nint)(&ownTable), derivedObject = (nint)(&derivedTable), otherObject = (nint)(&otherTable);
            Assert.True(TradeCoalescer.IsOffsite(ownObject, (nint)ownTable, run));
            Assert.True(TradeCoalescer.IsOffsite(derivedObject, (nint)ownTable, run));
            Assert.False(TradeCoalescer.IsOffsite(otherObject, (nint)ownTable, run));
            Assert.False(TradeCoalescer.IsOffsite(0, (nint)ownTable, run));
            Assert.False(TradeCoalescer.IsOffsite(ownObject, (nint)ownTable, 0));
        }
        var low = new nint[] { 0x1234 };
        fixed (nint* p = low) Assert.False(TradeCoalescer.IsOffsite((nint)(&p), 0, run));
    }

    [Fact]
    public void BeforeAnEffectNothingRunsWhileTheListIsNotThere()
    {
        TradeCoalescer.Effect(P(1));
        TradeCoalescer.Flush();
        Assert.Empty(_order);
    }
}
