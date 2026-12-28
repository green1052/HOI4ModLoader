using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The tree's clear on paper: every node is freed exactly once, right branches more than 128 deep too, and the tree ends empty.</summary>
public class TreeClearTests
{
    private const int NodeBytes = 0x30, Left = 0, Parent = 8, Right = 0x10, IsNil = 0x19;

    private static unsafe byte* Node(byte* nodes, int i) => nodes + NodeBytes * i;

    [Fact]
    public unsafe void EveryNodeIsFreedOnceHoweverDeepTheRightBranchesGoAndTheTreeEndsEmpty()
    {
        // A left spine of 300 nodes, every one with a right child that has a right child: 900 nodes to free, so
        // the stack of 128 overflows and the right ones beyond it go the recursive way.
        const int spine = 300, nodes = 3 * spine;
        var freed = new List<nint>();
        var delete = TreeClear.Delete;
        TreeClear.Delete = (node, size) => { Assert.Equal((nuint)NodeBytes, size); freed.Add(node); };
        try
        {
            fixed (byte* memory = new byte[NodeBytes * (nodes + 2)])
            {
                var nil = Node(memory, nodes);
                nil[IsNil] = 1;
                var head = Node(memory, nodes + 1);
                head[IsNil] = 1;
                var tree = memory; // the tree: the head's address, then the size
                *(nint*)tree = (nint)head;
                *(long*)(tree + 8) = nodes;
                var parent = head;
                for (var i = 0; i < spine; i++)
                {
                    var node = Node(memory, 3 * i);
                    var right = Node(memory, 3 * i + 1);
                    var rightRight = Node(memory, 3 * i + 2);
                    *(byte**)(parent + Parent) = node;
                    *(byte**)(node + Left) = i + 1 < spine ? Node(memory, 3 * (i + 1)) : nil;
                    *(byte**)(node + Right) = right;
                    *(byte**)(right + Left) = nil;
                    *(byte**)(right + Right) = rightRight;
                    *(byte**)(rightRight + Left) = nil;
                    *(byte**)(rightRight + Right) = nil;
                    parent = node;
                }

                TreeClear.FreeAll(head, (nint)tree, *(byte**)(head + Parent));

                Assert.Equal(nodes, freed.Count);
                Assert.Equal(freed.Count, freed.Distinct().Count());
                for (var i = 0; i < nodes; i++)
                {
                    nint node = (nint)Node(memory, i);
                    Assert.Contains(node, freed);
                }
                Assert.Equal((nint)head, *(nint*)(head + Parent));
                Assert.Equal((nint)head, *(nint*)(head + Left));
                Assert.Equal((nint)head, *(nint*)(head + Right));
                Assert.Equal(0L, *(long*)(tree + 8));
            }
        }
        finally { TreeClear.Delete = delete; }
    }

    [Fact]
    public unsafe void AnEmptyTreeIsOnlyResetAndTheRecursiveWayFreesRightFirstThenTheNodeThenLeft()
    {
        fixed (byte* memory = new byte[NodeBytes * 8])
        {
            var nil = Node(memory, 3);
            nil[IsNil] = 1;
            var tree = memory + NodeBytes * 4; // the tree: the head's address, then the size
            *(nint*)tree = (nint)nil;
            *(long*)(tree + 8) = 5;
            TreeClear.Reset(nil, (nint)tree);
            Assert.Equal((nint)nil, *(nint*)(nil + Parent));
            Assert.Equal((nint)nil, *(nint*)(nil + Right));
            Assert.Equal(0L, *(long*)(tree + 8));

            // A root whose right child has a right child of its own, and whose left is a child with no children.
            var root = Node(memory, 0);
            var left = Node(memory, 1);
            var right = Node(memory, 2);
            var rightRight = Node(memory, 5);
            *(byte**)(root + Left) = left;
            *(byte**)(root + Right) = right;
            *(byte**)(left + Left) = nil;
            *(byte**)(left + Right) = nil;
            *(byte**)(right + Left) = nil;
            *(byte**)(right + Right) = rightRight;
            *(byte**)(rightRight + Left) = nil;
            *(byte**)(rightRight + Right) = nil;
            var origin = (nint)Node(memory, 0);
            var order = new List<int>();
            var delete = TreeClear.Delete;
            TreeClear.Delete = (node, _) => order.Add((int)(node - origin) / NodeBytes);
            try
            {
                TreeClear.FreeDeep(root);
                Assert.Equal(new[] { 5, 2, 0, 1 }, order);
            }
            finally { TreeClear.Delete = delete; }
        }
    }
}
