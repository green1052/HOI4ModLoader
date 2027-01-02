using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The orders' groups' owner on paper: the first group holding the order, whatever the groups' sizes.</summary>
public unsafe class OrderOwnerTests
{
    [Fact]
    public void TheFirstGroupHoldingTheOrderIsGivenAndNothingWhenNoneDoes()
    {
        var random = new Random(13);
        var groups = stackalloc nint[6];
        var orders = stackalloc nint[40];
        var groupBytes = stackalloc byte[0x220 * 6];
        var list = stackalloc byte[0x10];
        *(nint*)list = (nint)groups;
        for (var round = 0; round < 500; round++)
        {
            var n = random.Next(0, 7);
            *(int*)(list + 0x0C) = n;
            var cursor = 0;
            nint expected = 0;
            var wanted = random.Next(0, 50) == 0 ? 0 : (nint)(0x10000 + random.Next(0, 100));
            for (var g = 0; g < n; g++)
            {
                var group = groupBytes + 0x220 * g;
                groups[g] = (nint)group;
                var m = random.Next(-1, 9);
                if (cursor + Math.Max(m, 0) > 40) m = 0;
                *(int*)(group + 0x21C) = m;
                *(nint*)(group + 0x210) = (nint)(orders + cursor);
                for (var i = 0; i < m; i++) orders[cursor + i] = 0x10000 + random.Next(0, 100);
                if (m > 0 && random.Next(0, 3) == 0) orders[cursor + random.Next(0, m)] = wanted;
                if (expected == 0)
                    for (var i = 0; i < m; i++)
                        if (orders[cursor + i] == wanted) { expected = (nint)group; break; }
                cursor += Math.Max(m, 0);
            }
            Assert.Equal(expected, OrderOwner.Find((nint)list, wanted));
        }
    }
}
