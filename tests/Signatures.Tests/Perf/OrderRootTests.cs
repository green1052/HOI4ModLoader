using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The orders' groups on paper: a group that is out of date is refreshed under the write lock once, and from then on
/// it is read without any lock while nobody writes and nobody refreshes.
/// </summary>
public class OrderRootTests
{
    private const int Book = 0x10, Writers = 0x14, Parent = 0x18, Root = 0x20, Dirty = 0x28;

    [Fact]
    public unsafe void AnOutOfDateGroupIsRefreshedUnderTheWriteLockOnceAndThenReadWithoutAnyLock()
    {
        var order = new byte[0x40];
        fixed (byte* p = order)
        {
            var at = (nint)p;
            p[Dirty] = 1;
            var before = OrderRoot.Version(at);
            var locks = 0;
            var unlocks = 0;
            var updates = 0;
            OrderRoot.Act write = book => { Assert.Equal(at + Book, book); locks++; *(int*)(book + 4) = 1; };
            OrderRoot.Act unwrite = book => { unlocks++; *(int*)(book + 4) = 0; };
            OrderRoot.Act update = o => { updates++; *(nint*)(o + Root) = (nint)0x22220000; *(nint*)(o + Parent) = (nint)0x11110000; *(byte*)(at + Dirty) = 0; };

            Assert.Equal((nint)0x22220000, OrderRoot.Read(at, Root, write, update, unwrite));
            Assert.Equal((nint)0x11110000, OrderRoot.Read(at, Parent, write, update, unwrite));
            Assert.Equal((nint)0x22220000, OrderRoot.Read(at, Root, write, update, unwrite));
            Assert.Equal((1, 1, 1), (locks, unlocks, updates));
            Assert.Equal(before + 2, OrderRoot.Version(at)); // odd around the refresh, even again after it
        }
    }

    [Fact]
    public unsafe void AWriterOnTheLockMakesTheReadTakeTheLockAndNothingElseDoes()
    {
        var order = new byte[0x40];
        fixed (byte* p = order)
        {
            var at = (nint)p;
            *(nint*)(at + Root) = (nint)0x33330000;
            var locks = 0;
            var unlocks = 0;
            var updates = 0;
            OrderRoot.Act write = _ => locks++;
            OrderRoot.Act unwrite = _ => unlocks++;
            OrderRoot.Act update = _ => updates++;

            *(int*)(at + Writers) = 1;                            // a writer holds the lock: nothing to refresh, still locked
            Assert.Equal((nint)0x33330000, OrderRoot.Read(at, Root, write, update, unwrite));
            Assert.Equal((1, 1, 0), (locks, unlocks, updates));
            *(int*)(at + Writers) = 0;
            Assert.Equal((nint)0x33330000, OrderRoot.Read(at, Root, write, update, unwrite));
            Assert.Equal((1, 1, 0), (locks, unlocks, updates));   // up to date and alone: no lock at all
        }
    }

    [Fact]
    public void TheStripeIsOneInSixtyFourByTheAddress()
    {
        Assert.Equal(0, OrderRoot.Stripe(0));
        Assert.Equal(1, OrderRoot.Stripe(0x40));
        Assert.Equal(63, OrderRoot.Stripe(0x3F << 6));
        Assert.Equal(0, OrderRoot.Stripe(64 * 64));
        Assert.Equal(5, OrderRoot.Stripe(unchecked((nint)0x1400000140)));
    }
}
