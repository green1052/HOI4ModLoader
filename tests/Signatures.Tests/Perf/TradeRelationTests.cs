using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The trade relation on paper: what blocks trade is read first, then the owner's influence on the target's country.</summary>
public class TradeRelationTests
{
    private const int Owner = 0x50, Target = 0x1F0, Block = 0x260, Block2 = 0x268, War = 0x2E8, Embargo = 0x2F8, Influences = 0xF0, InfluenceCount = 0xFC, TargetTag = 0x2D0;

    /// <summary>
    /// A diplomatic relation (0x300 bytes) whose owner is tag 3 and whose target is tag 7, in a world whose tag table
    /// is at +0x40 and whose country list at +0x200: tag 3 is index 2, tag 7 is index 1; the owner has three influences.
    /// </summary>
    private static unsafe (nint Relation, nint State) World(out long* influences)
    {
        var relation = (nint)NativeMemory.AllocZeroed(0x300);
        var state = (nint)NativeMemory.AllocZeroed(0x400);
        var owner = (nint)NativeMemory.AllocZeroed(0x110);
        influences = (long*)NativeMemory.AllocZeroed(3 * 8);
        *(nint*)(owner + Influences) = (nint)influences;
        *(int*)(owner + InfluenceCount) = 3;
        var tags = (uint*)NativeMemory.AllocZeroed(16 * 4);
        var list = (nint*)NativeMemory.AllocZeroed(16 * 8);
        tags[3] = 2;
        tags[7] = 1;
        list[2] = owner;
        *(nint*)(state + 0x40) = (nint)tags;     // the tag table's pointer
        *(nint*)(state + 0x200) = (nint)list;   // the country list's pointer
        *(uint*)(relation + Owner) = 3;
        *(nint*)(relation + Target) = (nint)NativeMemory.AllocZeroed(0x300);
        *(nint*)(*(nint*)(relation + Target) + TargetTag) = (nint)NativeMemory.AllocZeroed(0x10);
        *(uint*)(*(nint*)(*(nint*)(relation + Target) + TargetTag) + 8) = 7;
        return (relation, state);
    }

    [Fact]
    public unsafe void TradeNeedsNoEmbargoBlockOrWarAndAPositiveInfluence()
    {
        var (rel, state) = World(out var influences);
        byte Allows() => TradeRelation.Allows(rel, state, 0x40, 0x200);

        Assert.Equal((byte)0, Allows());                      // no influence on the target (index 1)
        influences[1] = 5;
        Assert.Equal((byte)1, Allows());
        influences[1] = -1;
        Assert.Equal((byte)0, Allows());
        influences[1] = 1;

        *(long*)(rel + Embargo) = 1;
        Assert.Equal((byte)0, Allows());
        *(long*)(rel + Embargo) = 0;
        *(long*)(rel + Block) = 1;
        Assert.Equal((byte)0, Allows());
        *(long*)(rel + Block) = 0;
        *(long*)(rel + Block2) = 1;
        Assert.Equal((byte)0, Allows());
        *(long*)(rel + Block2) = 0;

        var war = stackalloc byte[0x50];
        *(nint*)(rel + War) = (nint)war;
        war[0x49] = 1;                                        // a war that has not begun: trade goes on
        Assert.Equal((byte)1, Allows());
        war[0x49] = 0;
        Assert.Equal((byte)0, Allows());
        *(nint*)(rel + War) = 0;
        Assert.Equal((byte)1, Allows());

        *(int*)(*(nint*)(*(nint*)(state + 0x200) + 2 * 8) + InfluenceCount) = 0; // the owner has no influences at all
        Assert.Equal((byte)0, Allows());
    }

    [Fact]
    public unsafe void AZeroTagIsIndexZero()
    {
        var (rel, state) = World(out var influences);
        *(uint*)(*(nint*)(*(nint*)(rel + Target) + TargetTag) + 8) = 0; // the target's tag is 0: its index is 0
        influences[0] = 2;
        Assert.Equal((byte)1, TradeRelation.Allows(rel, state, 0x40, 0x200));
        influences[0] = 0;
        Assert.Equal((byte)0, TradeRelation.Allows(rel, state, 0x40, 0x200));
    }
}
