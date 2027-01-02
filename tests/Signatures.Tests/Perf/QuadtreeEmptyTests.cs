using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The quadtree's empty nodes on made-up trees: a model of the game's update over the tree reaches the nodes with
/// entities with the same visibility whether the two places are bypassed or not, with fewer calls and fewer
/// visibility tests, and never passes over a node that has entities. Also where the installed game keeps the places.
/// </summary>
public unsafe class QuadtreeEmptyTests
{
    /// <summary>What a walk of the tree did: the nodes with entities reached, with their visibility, and the calls and visibility tests it took.</summary>
    private sealed class Walk(List<(int Index, byte Visible)> reached)
    {
        internal readonly List<(int Index, byte Visible)> Reached = reached;
        internal int Calls, Tests;
    }

    /// <summary>The game's update over a tree, or the same with the two places bypassed (<paramref name="bypass"/>): the visibility test is a stand-in fixed per node.</summary>
    private static void Update(int* counts, int maxDepth, int index, int depth, byte visible, bool bypass, Walk walk)
    {
        walk.Calls++;
        if (bypass && QuadtreeEmpty.Idle(counts, index, depth, maxDepth)) return; // straight to the end: no visibility worked out
        byte now = 0;
        if (visible != 0) { walk.Tests++; now = (byte)((index * 7 + 3) % 5 != 0 ? 1 : 0); }
        if (counts[index] - 1 >= 0) walk.Reached.Add((index, now));
        if ((uint)(depth + 1) >= (uint)maxDepth) return;
        for (var k = 0; k < 4; k++)
        {
            var child = index * 4 + 1 + k;
            if (bypass && QuadtreeEmpty.Idle(counts, child, depth + 1, maxDepth)) continue; // the call would only work out its visibility
            Update(counts, maxDepth, child, depth + 1, now, bypass, walk);
        }
    }

    private static int Nodes(int depth) => (int)((4L << (2 * depth)) - 1) / 3; // 1 + 4 + ... + 4^depth

    [Theory]
    [InlineData(0.2, 3, 1)]
    [InlineData(0.5, 4, 2)]
    [InlineData(0.9, 5, 3)]
    [InlineData(1.0, 4, 4)]
    [InlineData(0.05, 2, 5)]
    public void TheNodesWithEntitiesAreReachedTheSameWay(double empty, int depth, int seed)
    {
        var random = new Random(seed);
        var count = Nodes(depth);
        var counts = (int*)NativeMemory.Alloc((nuint)count * sizeof(int));
        try
        {
            for (var i = 0; i < count; i++) counts[i] = random.NextDouble() < empty ? 0 : random.Next(1, 20);
            var game = new Walk([]);
            Update(counts, depth, 0, 0, 1, false, game);
            var bypassed = new Walk([]);
            Update(counts, depth, 0, 0, 1, true, bypassed);
            Assert.Equal(game.Reached, bypassed.Reached);
            Assert.True(bypassed.Calls <= game.Calls, $"{bypassed.Calls} calls after, {game.Calls} before");
            Assert.True(bypassed.Tests <= game.Tests, $"{bypassed.Tests} tests after, {game.Tests} before");
        }
        finally { NativeMemory.Free(counts); }
    }

    [Fact]
    public void AnEmptyTreeOfTheLastDepthIsPassedOverAndANodeWithEntitiesNever()
    {
        var counts = stackalloc int[21]; // a tree two deep: a root, four children, sixteen leaves
        counts[2] = 3; counts[4] = 1;
        Assert.True(QuadtreeEmpty.Idle(counts, 5, 2, 3));   // empty, and one depth from the tree's depth
        Assert.False(QuadtreeEmpty.Idle(counts, 0, 1, 3));  // empty, with a depth left under it
        Assert.False(QuadtreeEmpty.Idle(counts, 2, 2, 3));  // with entities
        Assert.True(QuadtreeEmpty.Idle(counts, 5, 9, 3));   // a depth past the tree's: unsigned, as the game compares
        var game = new Walk([]);
        Update(counts, 2, 0, 0, 1, false, game);
        var bypassed = new Walk([]);
        Update(counts, 2, 0, 0, 1, true, bypassed);
        Assert.Equal(game.Reached, bypassed.Reached);
        Assert.Equal(2, bypassed.Reached.Count); // nodes 2 and 4
        Assert.True(bypassed.Calls < game.Calls);
    }

    [Fact]
    public void ThePlacesAreWhereTheInstalledGameHasThem()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var start = image.FindAll(Performance.Signatures.QuadtreeUpdate)[0];
        var places = QuadtreeEmpty.Read(start, image.Function(start));
        Assert.Equal(start + 0x83, places.Node);
        Assert.Equal(start + 0x1A30, places.Child);
        Assert.Equal(start + 0x1A6D, places.End);
        Assert.Equal("48895560450F57C0", Convert.ToHexString(new ReadOnlySpan<byte>((void*)places.Node, 8)));
        Assert.Equal("4C8D9C24D8050000", Convert.ToHexString(new ReadOnlySpan<byte>((void*)places.End, 8)));
        Assert.Equal("FFC683FE04", Convert.ToHexString(new ReadOnlySpan<byte>((void*)(places.Child + 0x27), 5))); // inc esi; cmp esi,4
        Assert.Equal(0x22FBBB0, start - image.Base);
    }
}
