using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The sparse set's remove all on paper: the entry at the set's index goes in one step, a stale index map falls back to the walk, and the moved entries' indices follow them.</summary>
public class SparseRemoveTests
{
    private const int Array = 0xC8, Size = 0xD4, IndexMap = 0xE0, IndexCap = 0xEC;

    /// <summary>A container whose array holds <paramref name="entries"/> (tags as pointers), with an index map of 16.</summary>
    private static unsafe byte* Container(byte* memory, byte** entries, int size, int[] map)
    {
        var container = memory;
        *(byte***)(container + Array) = entries;
        *(int*)(container + Size) = size;
        var indices = (int*)(container + 0x300);
        *(int**)(container + IndexMap) = indices;
        *(int*)(container + IndexCap) = 16;
        for (var i = 0; i < 16; i++) indices[i] = map[i];
        return container;
    }

    private static unsafe byte* Tagged(byte* memory, int at, uint tag)
    {
        var p = memory + 0x40 * at;
        *(uint*)p = tag;
        return p;
    }

    [Fact]
    public unsafe void TheEntryAtTheSetsIndexIsTakenOutInOneStepAndTheOneThatTookItsPlaceIsReindexed()
    {
        var memory = (byte*)NativeMemory.AllocZeroed((nuint)0x400);
        try
        {
            // Tags 1..6 are indices 1..6; the tag 0 is the index 0.
            SparseRemove.IndexOf = tag => (int)tag;
            var self = Tagged(memory, 1, 3);
            var other = Tagged(memory, 2, 5);
            var entries = (byte**)(memory + 0x200);
            entries[0] = Tagged(memory, 3, 1);
            entries[1] = self;
            entries[2] = Tagged(memory, 4, 2);
            entries[3] = other;
            var map = new int[16];
            map[1] = 0; map[3] = 1; map[2] = 2; map[5] = 3;
            var container = Container(memory, entries, 4, map);
            var indices = *(int**)(container + IndexMap);

            SparseRemove.TakeOut(container, self, 3);

            Assert.Equal(3, *(int*)(container + Size));
            Assert.Equal((nint)entries[0], (nint)Tagged(memory, 3, 1));
            Assert.Equal((nint)other, (nint)entries[1]);
            Assert.Equal((nint)Tagged(memory, 4, 2), (nint)entries[2]);
            Assert.Equal(-1, indices[3]);
            Assert.Equal(1, indices[5]);
            Assert.Equal(0, indices[1]);
        }
        finally { NativeMemory.Free(memory); }
    }

    [Fact]
    public unsafe void AStaleIndexMapFallsBackToTheWalkAndNothingHappensWithoutAnEntryInTheMap()
    {
        var memory = (byte*)NativeMemory.AllocZeroed((nuint)0x400);
        try
        {
            SparseRemove.IndexOf = tag => (int)tag;
            var self = Tagged(memory, 1, 4);
            var last = Tagged(memory, 2, 6);
            var entries = (byte**)(memory + 0x200);
            entries[0] = Tagged(memory, 3, 1);
            entries[1] = self;
            entries[2] = Tagged(memory, 4, 2);
            entries[3] = self;
            entries[4] = last;
            var map = new int[16];
            map[4] = 0; // stale: the set is not at its index
            var container = Container(memory, entries, 5, map);
            var indices = *(int**)(container + IndexMap);

            SparseRemove.TakeOut(container, self, 4);

            // Both occurrences go: the first gets the last entry, the second the one before it.
            Assert.Equal(3, *(int*)(container + Size));
            Assert.Equal((nint)Tagged(memory, 3, 1), (nint)entries[0]);
            Assert.Equal((nint)last, (nint)entries[1]);
            Assert.Equal((nint)Tagged(memory, 4, 2), (nint)entries[2]);
            Assert.Equal(1, indices[6]);
            Assert.Equal(-1, indices[4]);

            // No entry in the map, or the index beyond the map: nothing changes.
            *(int*)(container + Size) = 3;
            SparseRemove.TakeOut(container, self, 9);
            Assert.Equal(3, *(int*)(container + Size));
            SparseRemove.TakeOut(container, self, 20);
            Assert.Equal(3, *(int*)(container + Size));
            Assert.Equal(-1, indices[9]);
        }
        finally { NativeMemory.Free(memory); }
    }

    [Fact]
    public unsafe void TheWalkSwapsEveryOccurrenceOutWithoutAdvancingOverTheEntryThatCameIn()
    {
        var memory = (byte*)NativeMemory.AllocZeroed((nuint)0x400);
        try
        {
            SparseRemove.IndexOf = tag => (int)tag;
            var self = Tagged(memory, 1, 7);
            var entries = (byte**)(memory + 0x200);
            entries[0] = self;
            entries[1] = self;
            entries[2] = Tagged(memory, 3, 8);
            var map = new int[16];
            var container = Container(memory, entries, 3, map);

            Assert.Equal(1, SparseRemove.Walk(entries, self, 3, *(int**)(container + IndexMap), 16));
            Assert.Equal((nint)Tagged(memory, 3, 8), (nint)entries[0]);
            Assert.Equal(0, (*(int**)(container + IndexMap))[8]);
        }
        finally { NativeMemory.Free(memory); }
    }
}
