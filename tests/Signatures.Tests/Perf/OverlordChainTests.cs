using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The overlords' chains on paper: this side's chain is walked from the country up, each against the other side's
/// chain from its country up, and the first match is the answer.
/// </summary>
public class OverlordChainTests
{
    /// <summary>A country of 0x1000 bytes: its tag at +8, its diplomacy at +0xF88 with the overlord's tag at +0x188.</summary>
    private static unsafe nint Country(int tag, int overlord)
    {
        var country = (nint)NativeMemory.AllocZeroed(0x1000);
        *(int*)(country + 8) = tag;
        *(nint*)(country + 0xF88) = (nint)NativeMemory.AllocZeroed(0x200);
        *(int*)(*(nint*)(country + 0xF88) + 0x188) = overlord;
        return country;
    }

    // This side: A (tag 1) under B (tag 2) under C (tag 3); the other side: X (tag 10) under Y (tag 11).
    private static Dictionary<int, nint> Sides() => new()
    {
        [1] = Country(1, 2), [2] = Country(2, 3), [3] = Country(3, 0),
        [10] = Country(10, 11), [11] = Country(11, 0),
    };

    [Fact]
    public unsafe void TheFirstOfThisSideAtWarWithAnyOfTheOthersChainIsGiven()
    {
        var sides = Sides();
        var a = sides[1];
        var b = sides[2];
        var asked = new List<(nint Side, int Tag)>();
        OverlordChain.World world = new(t => sides[t], t => t, (side, tag) => { asked.Add((side, tag)); return (byte)(side == b && tag == 11 ? 1 : 0); }, (_, _, _, _) => 0);

        var output = stackalloc byte[16];
        var tag = stackalloc int[1];
        tag[0] = 10;
        Assert.Equal((long)output, (long)OverlordChain.FindWar((nint)output, a, (nint)tag, world, () => (nint)0x1234));
        Assert.Equal(new[] { (a, 10), (a, 11), (b, 10), (b, 11) }, asked);
        Assert.Equal((long)b, (long)*(nint*)output);
        Assert.Equal(11, *(int*)(output + 8));
        Assert.Equal(0, *(int*)(output + 12));
    }

    [Fact]
    public unsafe void NothingIsGivenWhenNobodyIsAtWarAndTheGameIsAskedForALongChain()
    {
        var sides = Sides();
        OverlordChain.World world = new(t => sides[t], t => t, (_, _) => 0, (_, _, _, _) => 0);
        var output = stackalloc byte[16];
        var tag = stackalloc int[1];
        tag[0] = 11;
        Assert.Equal((long)output, (long)OverlordChain.FindWar((nint)output, sides[1], (nint)tag, world, () => (nint)0x1234));
        Assert.Equal(0L, (long)*(nint*)output);
        Assert.Equal(0, *(int*)(output + 8));

        // A chain of 65 asks the game; one of 64 is still walked.
        for (var t = 100; t < 165; t++) sides[t] = Country(t, t == 164 ? 0 : t + 1);
        tag[0] = 100;
        Assert.Equal(0x1234L, (long)OverlordChain.FindWar((nint)output, sides[1], (nint)tag, world, () => (nint)0x1234));
        tag[0] = 101;
        Assert.Equal((long)output, (long)OverlordChain.FindWar((nint)output, sides[1], (nint)tag, world, () => (nint)0x1234));
    }

    [Fact]
    public unsafe void TheAllianceIsByTheSlowTestOrByTheSameTagOrIndex()
    {
        var sides = Sides();
        sides[12] = Country(12, 0);
        var index = new Dictionary<int, int> { [10] = 5, [12] = 5 }; // two tags of one index
        var slow = new List<(nint Side, int Tag, int Index, byte One, byte Zero)>();
        OverlordChain.World world = new(t => sides[t], t => index.GetValueOrDefault(t, t), (_, _) => 0,
            (side, pair, one, zero) =>
            {
                var p = (int*)pair;
                slow.Add((side, p[0], p[1], one, zero));
                return (byte)(side == sides[3] && p[0] == 10 ? 1 : 0);
            });
        var output = stackalloc byte[16];
        var tag = stackalloc int[1];

        tag[0] = 10;
        Assert.Equal((long)output, (long)OverlordChain.FindAlly((nint)output, sides[1], (nint)tag, world, () => (nint)0x1234));
        Assert.Equal((long)sides[3], (long)*(nint*)output);                  // C through the slow test, with (1, 0) and the tag's index
        Assert.Equal(10, *(int*)(output + 8));
        Assert.Equal((sides[3], 10, 5, (byte)1, (byte)0), slow[^1]);
        Assert.Equal(5, slow.Count);                             // A and B ask for both of the chain, C for the first

        tag[0] = 2;                                               // this side's own B is in the other chain: the same tag, no test
        slow.Clear();
        Assert.Equal((long)output, (long)OverlordChain.FindAlly((nint)output, sides[1], (nint)tag, world, () => (nint)0x1234));
        Assert.Equal((long)sides[2], (long)*(nint*)output);
        Assert.Equal(2, *(int*)(output + 8));
        Assert.Equal(2, slow.Count);                              // only A asks, for B and C

        tag[0] = 12;                                              // another tag of X's index: no test either
        slow.Clear();
        Assert.Equal((long)output, (long)OverlordChain.FindAlly((nint)output, sides[10], (nint)tag, world, () => (nint)0x1234));
        Assert.Equal((long)sides[10], (long)*(nint*)output);
        Assert.Equal(12, *(int*)(output + 8));
        Assert.Empty(slow);
    }
}
