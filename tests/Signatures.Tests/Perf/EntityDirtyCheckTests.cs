using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The entities' dirty check on paper: which of the adjacent provinces' units the sweep marks and in what order, with
/// the game's three functions replaced by ones that note their answers; and the places the check reads in the
/// installed game.
/// </summary>
public unsafe class EntityDirtyCheckTests
{
    private static readonly List<nint> Marked = [];
    private static uint _seenRaw, _seenIndex;

    [UnmanagedCallersOnly] private static int Relation(nint other, uint* pair)
    {
        _seenRaw = pair[0];
        _seenIndex = pair[1];
        return *(int*)(other + 0x400) - (pair[1] == 7 ? 1 : 0);
    }

    [UnmanagedCallersOnly] private static byte Flag(nint other) => *(byte*)(other + 0x404);

    [UnmanagedCallersOnly] private static void Mark(nint other, int index, byte flag, int zero)
    {
        *(int*)(other + 0x408) = index;
        *(byte*)(other + 0x40C) = flag;
        *(int*)(other + 0x410) = zero;
        lock (Marked) Marked.Add(other);
    }

    [Fact]
    public void TheUnitsTheGameWouldMarkAreMarkedInItsOrder()
    {
        var random = new Random(31);
        const int othersCount = 48, provincesCount = 8, adjacencyCount = 12, listRoom = 16;
        var others = new byte*[othersCount];
        for (var k = 0; k < othersCount; k++) others[k] = (byte*)NativeMemory.AllocZeroed(0x420);
        var provinces = (byte*)NativeMemory.AllocZeroed(0x108 * provincesCount);
        var table = (nint*)NativeMemory.AllocZeroed(8 * provincesCount);
        var adjacencies = (byte*)NativeMemory.AllocZeroed(0x30 * adjacencyCount);
        var lists = (nint*)NativeMemory.AllocZeroed(8 * provincesCount * listRoom);
        try
        {
            for (var p = 0; p < provincesCount; p++)
            {
                table[p] = (nint)(provinces + 0x108 * p);
                *(nint*)(provinces + 0x108 * p + 0xF8) = (nint)(lists + listRoom * p);
            }
            uint* pair = stackalloc uint[2];
            for (var round = 0; round < 300; round++)
            {
                foreach (var other in others) NativeMemory.Clear(other, 0x420);
                lock (Marked) Marked.Clear();
                var raw = (uint)random.Next(0, 1000);
                var index = (uint)random.Next(0, 1000);
                pair[0] = raw;
                pair[1] = index;
                for (var p = 0; p < provincesCount; p++)
                {
                    var count = random.Next(0, listRoom + 1);
                    *(int*)(provinces + 0x108 * p + 0x104) = count;
                    for (var u = 0; u < count; u++)
                    {
                        var other = others[random.Next(0, othersCount)];
                        *(lists + listRoom * p + u) = (nint)other;
                        *(int*)(other + 0x20C) = random.Next(0, 3) == 0 ? random.Next(1, 10) : random.Next(-5, 1);
                        *(int*)(other + 0x374) = random.Next(0, 2);
                        *(int*)(other + 0x400) = random.Next(-2, 4);
                        *(byte*)(other + 0x404) = (byte)random.Next(0, 2);
                    }
                }
                // The game's order: each adjacency entry from the first, and each of its province's units from the first;
                // a unit met twice is asked twice, as nothing of the sweep changes what it is asked.
                var expected = new List<nint>();
                var entries = random.Next(0, adjacencyCount + 1);
                for (var a = 0; a < entries; a++)
                {
                    var province = random.Next(0, provincesCount);
                    *(int*)(adjacencies + 0x30 * a + 8) = province;
                    var units = lists + listRoom * province;
                    for (var u = 0; u < *(int*)(provinces + 0x108 * province + 0x104); u++)
                    {
                        var other = (byte*)units[u];
                        if (*(int*)(other + 0x20C) > 0 || *(int*)(other + 0x374) != 0) continue;
                        if (*(int*)(other + 0x400) - (index == 7 ? 1 : 0) > 1 || *(byte*)(other + 0x404) != 0) continue;
                        expected.Add((nint)other);
                    }
                }
                EntityDirtyCheck.Sweep(adjacencies, adjacencies + 0x30L * entries, (byte**)table, pair, index,
                    (delegate* unmanaged<nint, uint*, int>)&Relation, (delegate* unmanaged<nint, byte>)&Flag, (delegate* unmanaged<nint, int, byte, int, void>)&Mark);
                Assert.Equal(expected.ToArray(), Marked.ToArray());
                foreach (var other in expected)
                {
                    Assert.Equal((int)index, *(int*)(other + 0x408));
                    Assert.Equal((byte)1, *(byte*)(other + 0x40C));
                    Assert.Equal(0, *(int*)(other + 0x410));
                }
                if (Marked.Count > 0)
                {
                    Assert.Equal(raw, _seenRaw);
                    Assert.Equal(index, _seenIndex);
                }
            }
        }
        finally
        {
            foreach (var other in others) NativeMemory.Free(other);
            NativeMemory.Free(provinces);
            NativeMemory.Free(table);
            NativeMemory.Free(adjacencies);
            NativeMemory.Free(lists);
        }
    }

    [Fact]
    public void ThePlacesAreWhereTheInstalledGameHasThem()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = image.FindAll(Performance.Signatures.EntityDirtyCheck)[0];
        var game = JitLayout.Resolve(image);
        var tagIndex = image.FindAll(Performance.Signatures.LeafTagIndex)[0];
        var l = EntityDirtyCheck.Read(at, game.GameState, tagIndex);
        Assert.Equal(at, image.Function(at).Begin);
        Assert.Equal(image.Base + 0xC57780, l.Relation);
        Assert.Equal(image.Base + 0xDDFA20, l.Flag);
        Assert.Equal(image.Base + 0xC5B440, l.Mark);
        Assert.Equal(image.Base + 0xC0C530, tagIndex); // the tag's index leaf, asked twice
        Assert.Equal(image.Base + 0x33EE030, game.GameState);
        Assert.True(image.InCode(l.Relation, 1));
        Assert.True(image.InCode(l.Flag, 1));
        Assert.True(image.InCode(l.Mark, 1));
    }
}
