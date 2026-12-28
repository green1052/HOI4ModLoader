using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The scope tree's soft clear on paper: subtrees first, every child's counter 0, the children onto the pool by one copy when there is room and through the insert otherwise.</summary>
public class ScopeTreeClearTests
{
    private const int Children = 0x18, Count = 0x24, Pool = 0x30, PoolCap = 0x38, PoolSize = 0x3C, Node = 0x60;

    [Fact]
    public unsafe void SubtreesAreClearedFirstThenTheChildrenGoOntoThePoolByOneCopy()
    {
        fixed (byte* memory = new byte[0x400])
        {
            var self = memory;                        // the tree, then a pool of 16 places
            var pool = memory + 0x40;
            var children = (byte**)(memory + 0x100);  // three children, then their grandchildren
            var node = memory + 0x120;
            var grandchildren = (byte**)(memory + 0x260);
            var grand = memory + 0x280;
            var grandPool = memory + 0x380;
            *(byte**)(self + Children) = (byte*)children;
            *(int*)(self + Count) = 3;
            *(byte**)(self + Pool) = pool;
            *(int*)(self + PoolCap) = 16;
            *(int*)(self + PoolSize) = 2;
            for (var i = 0; i < 3; i++)
            {
                children[i] = node + Node * i;
                *(int*)(node + Node * i + 0x1C) = 7;
            }
            // The middle child's own tree (at +0x10 of the node) has two children and a pool with room for them.
            var middle = children[1];
            var middleTree = middle + 0x10;
            *(byte**)(middleTree + Children) = (byte*)grandchildren;
            *(int*)(middleTree + Count) = 2;
            *(byte**)(middleTree + Pool) = grandPool;
            *(int*)(middleTree + PoolCap) = 4;
            *(int*)(middleTree + PoolSize) = 1;
            grandchildren[0] = grand;
            grandchildren[1] = grand + Node;
            *(int*)(grand + 0x1C) = 9;
            *(int*)(grand + Node + 0x1C) = 9;

            var appended = new List<(nint Pool, int Size, nint First, int Count)>();
            var append = ScopeTreeClear.Append;
            ScopeTreeClear.Append = (pool, size, first, count) => { appended.Add((pool, size, first, count)); return 0; };
            try { ScopeTreeClear.Soft(self); }
            finally { ScopeTreeClear.Append = append; }

            Assert.Empty(appended);
            Assert.Equal(3, *(int*)(middleTree + PoolSize)); // the two grandchildren after the one place taken
            Assert.Equal((nint)grand, *(nint*)(grandPool + 8));
            Assert.Equal((nint)(grand + Node), *(nint*)(grandPool + 16));
            Assert.Equal(0, *(int*)(grand + 0x1C));
            Assert.Equal(0, *(int*)(grand + Node + 0x1C));
            Assert.Equal(0, *(int*)(middleTree + Count));
            Assert.Equal(5, *(int*)(self + PoolSize));
            Assert.Equal((nint)children[0], *(nint*)(pool + 16));
            Assert.Equal((nint)children[1], *(nint*)(pool + 24));
            Assert.Equal((nint)children[2], *(nint*)(pool + 32));
            for (var i = 0; i < 3; i++) Assert.Equal(0, *(int*)(node + Node * i + 0x1C));
            Assert.Equal(0, *(int*)(self + Count));
        }
    }

    [Fact]
    public unsafe void WithoutRoomTheGameInsertsAndATreeWithoutChildrenIsLeftAlone()
    {
        fixed (byte* memory = new byte[0x100])
        {
            var self = memory;
            var children = (byte**)(memory + 0x40);
            var appended = new List<(nint Pool, int Size, nint First, int Count)>();
            var append = ScopeTreeClear.Append;
            ScopeTreeClear.Append = (pool, size, first, count) => { appended.Add((pool, size, first, count)); return 0; };
            try
            {
                *(byte**)(self + Children) = (byte*)children;
                *(int*)(self + Count) = 3;
                *(nint*)(self + Pool) = 0; // no pool: the game's insert
                *(int*)(self + PoolSize) = 2;
                children[0] = memory + 0x80;
                children[1] = memory + 0x80;
                children[2] = memory + 0x80;
                *(int*)(memory + 0x80 + 0x1C) = 4;
                ScopeTreeClear.Soft(self);
                Assert.Equal(((nint)self + Pool, 2, (nint)children, 3), Assert.Single(appended));
                Assert.Equal(0, *(int*)(memory + 0x80 + 0x1C));
                Assert.Equal(0, *(int*)(self + Count));

                // No children: nothing is done at all, not even the count or the pool.
                *(int*)(self + Count) = -1;
                *(int*)(self + PoolSize) = 7;
                ScopeTreeClear.Soft(self);
                Assert.Single(appended);
                Assert.Equal(-1, *(int*)(self + Count));
                Assert.Equal(7, *(int*)(self + PoolSize));
            }
            finally { ScopeTreeClear.Append = append; }
        }
    }
}
