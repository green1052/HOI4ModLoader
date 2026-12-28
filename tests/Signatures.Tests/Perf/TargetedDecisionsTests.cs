using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The targeted decisions on paper: the work of a pass is its three counters together, and a pass without work clears the two counts.</summary>
public class TargetedDecisionsTests
{
    [Fact]
    public unsafe void AnyQueuedWorkKeepsThePassGoingAndOnlyAClearOfTheCountsEndsAnIdleOne()
    {
        fixed (byte* manager = new byte[0x200])
        {
            Assert.Equal(0u, TargetedDecisions.Work(manager));

            *(uint*)(manager + 0xF4) = 3;
            Assert.Equal(3u, TargetedDecisions.Work(manager));
            *(uint*)(manager + 0xF4) = 0;
            *(uint*)(manager + 0x19C) = 1;
            Assert.Equal(1u, TargetedDecisions.Work(manager));
            *(uint*)(manager + 0x19C) = 0;
            *(uint*)(manager + 0x1B4) = 0x80000000;
            Assert.Equal(0x80000000u, TargetedDecisions.Work(manager));

            // The counts of the two lists are cleared, and nothing else is touched.
            *(uint*)(manager + 0x16C) = 7;
            *(uint*)(manager + 0x184) = 9;
            *(uint*)(manager + 0x1B4) = 0;
            TargetedDecisions.Clear(manager);
            Assert.Equal(0u, *(uint*)(manager + 0x16C));
            Assert.Equal(0u, *(uint*)(manager + 0x184));
            Assert.Equal(0u, TargetedDecisions.Work(manager));
        }
    }
}
