using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The accumulation of a unit's statistics on paper: each share times its modifier and the two scales, with the
/// game's exceptions, added or kept when larger.
/// </summary>
public class StatAccumulationTests
{
    private const long All = 100000, Half = 50000;

    [Fact]
    public void AStatisticTakesItsShareTimesTheModifierAndBothScales()
    {
        Assert.Equal(All, StatAccumulation.Scaled(5, All, 0, 0, All, All, All, 1));
        Assert.Equal(Half, StatAccumulation.Scaled(5, Half, 0, 0, All, All, All, 1));
        Assert.Equal(2 * All, StatAccumulation.Scaled(5, All, All, 0, All, All, All, 1));          // a modifier of one doubles it
        Assert.Equal(Half, StatAccumulation.Scaled(5, All, 0, 0, Half, All, All, 1));
        Assert.Equal(Half, StatAccumulation.Scaled(5, All, 0, 0, All, Half, All, 1));
        Assert.Equal(3 * All / 2, StatAccumulation.Scaled(0x3D, All, 0, Half, All, All, All, 1));    // the one before the 3E takes the 3E's modifier too
        Assert.Equal(Half, StatAccumulation.Scaled(0x46, All, 0, 0, All, All, Half, 1));           // the 45th takes the division's multiplier, no second scale
        Assert.Equal(All, StatAccumulation.Scaled(0x46, All, 0, 0, All, Half, All, 1));
        Assert.Equal(All, StatAccumulation.Scaled(0x10, All, 0, 0, All, Half, All, 1));            // the 16th takes no second scale
        Assert.Equal(All / 4, StatAccumulation.Scaled(0x42, All, 0, 0, All, All, All, 4));        // the 41st is divided by the count
        Assert.Equal(0xFFFFFFFF, StatAccumulation.Scaled(0x42, All, 0, 0, All, All, All, 0));     // ... or is the game's mark of "no count"
        Assert.Equal(Half, StatAccumulation.Scaled(0x3F, All, 0, Half, All, Half, Half, 1));      // the 3E takes only the second scale
    }

    [Fact]
    public unsafe void TheSharesAreAddedOrKeptWhenLargerAndSomeStatisticsAreSkipped()
    {
        var dst = new long[12 + 0x4F];
        var mod = new long[12 + 0x4F];
        var src = new long[0x4F];
        dst[2] = All;                                                       // the division's multiplier
        for (var i = 0; i < 0x4F; i++) src[i] = i % 2 == 0 ? 0 : All;       // every other statistic
        src[3] = All;
        src[0x3F] = All;
        fixed (long* d = dst, m = mod, s = src)
        {
            StatAccumulation.Accumulate((nint)d, (nint)m, (nint)s, All, All, 0, 1, 0, 1);
            Assert.Equal(All, dst[12 + 1]);
            Assert.Equal(0, dst[12 + 2]);
            Assert.Equal(All, dst[12 + 0x4D]);                              // the last odd one, after the groups of four
            Assert.Equal(0, dst[12 + 0x4E]);
            Assert.Equal(0, dst[12 + 3]);                                   // the third is skipped on request
            Assert.Equal(0, dst[12 + 0x3F]);                                // the 3E is not allowed on request

            StatAccumulation.Accumulate((nint)d, (nint)m, (nint)s, All, All, 1, 0, 1, 1);
            Assert.Equal(All, dst[12 + 1]);                                 // the larger is kept: the same
            Assert.Equal(All, dst[12 + 3]);                                 // now taken
            Assert.Equal(All, dst[12 + 0x3F]);
            StatAccumulation.Accumulate((nint)d, (nint)m, (nint)s, All, Half, 1, 0, 1, 1);
            Assert.Equal(All, dst[12 + 1]);                                 // a half is not larger
            StatAccumulation.Accumulate((nint)d, (nint)m, (nint)s, All, All, 0, 0, 1, 1);
            Assert.Equal(2 * All, dst[12 + 1]);                             // added again
        }
    }
}
