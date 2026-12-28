using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The air bases' plane count on paper: every wing of every group of every base is added once.</summary>
public unsafe class AirBaseCountTests
{
    [Fact]
    public void EveryWingsCountIsAddedOnceWhateverTheGroupsSizes()
    {
        var random = new Random(11);
        var self = stackalloc byte[0x60];
        var bases = stackalloc nint[5];
        var baseBytes = stackalloc byte[0xD0 * 5];
        var groups = stackalloc nint[16];
        var groupBytes = stackalloc byte[0x40 * 16];
        var wings = stackalloc nint[64];
        var wingBytes = stackalloc byte[0x80 * 64];
        *(nint*)(self + 0x48) = (nint)bases;
        for (var round = 0; round < 300; round++)
        {
            var expected = 0;
            var nBases = random.Next(0, 6);
            *(int*)(self + 0x54) = nBases;
            var groupCursor = 0;
            var wingCursor = 0;
            for (var b = 0; b < nBases; b++)
            {
                var airBase = baseBytes + 0xD0 * b;
                bases[b] = (nint)airBase;
                var nGroups = random.Next(0, 4);
                if (groupCursor + nGroups > 16) nGroups = 0;
                *(nint*)(airBase + 0xB8) = (nint)(groups + groupCursor);
                *(int*)(airBase + 0xC4) = nGroups;
                for (var g = 0; g < nGroups; g++)
                {
                    var group = groupBytes + 0x40 * (groupCursor + g);
                    groups[groupCursor + g] = (nint)group;
                    var nWings = random.Next(0, 10);
                    if (wingCursor + nWings > 64) nWings = 0;
                    *(nint*)(group + 0x28) = (nint)(wings + wingCursor);
                    *(int*)(group + 0x34) = nWings;
                    for (var w = 0; w < nWings; w++)
                    {
                        var wing = wingBytes + 0x80 * (wingCursor + w);
                        wings[wingCursor + w] = (nint)wing;
                        var planes = random.Next(0, 2000);
                        *(int*)(wing + 0x7C) = planes;
                        expected += planes;
                    }
                    wingCursor += nWings;
                }
                groupCursor += nGroups;
            }
            Assert.Equal(expected, AirBaseCount.Sum((nint)self));
        }
    }
}
