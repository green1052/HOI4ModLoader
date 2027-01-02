using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The lookup of an object by its id on paper: the first object for a short array or a missing id, the place found the time before used again while it still holds, and a changed array walked again.</summary>
public class ObjectByIdTests
{
    // The ten objects' pointers in memory[0x40..), their 16-byte bodies in memory[0x100..): the arrays of a test go at memory + 0x200 and +0x260.
    private static unsafe byte** Build(byte* memory, int[] ids)
    {
        ObjectById.Reset();
        for (var i = 0; i < ids.Length; i++)
        {
            *(byte**)(memory + 0x40 + 8 * i) = memory + 0x100 + 16 * i;
            *(int*)(memory + 0x100 + 16 * i + 8) = ids[i];
        }
        return (byte**)(memory + 0x200);
    }

    [Fact]
    public unsafe void TheFirstObjectForAShortArrayOrAMissingIdAndTheFirstPlaceNeverLookedAt()
    {
        fixed (byte* memory = new byte[0x300])
        {
            var ids = new[] { 5, 7, 9, 11, 13, 15, 17, 19, 21, 23 };
            byte** objects = (byte**)(memory + 0x40);
            byte** data = Build(memory, ids);
            for (var i = 0; i < ids.Length; i++) data[i] = objects[i];
            Assert.True(ObjectById.Find(null, 4, 9) == null);
            Assert.True(ObjectById.Find(data, 0, 9) == null);
            Assert.Equal((nint)objects[3], (nint)ObjectById.Find(data + 3, 1, 99)); // one place: the first object, whatever the id
            Assert.Equal((nint)objects[0], (nint)ObjectById.Find(data, 10, 5));      // the id of the first place only: never looked at, so given as "not there"
            Assert.Equal((nint)objects[0], (nint)ObjectById.Find(data, 10, 8));
        }
    }

    [Fact]
    public unsafe void ThePlaceFoundBeforeIsUsedAgainWhileItsObjectStillHasTheId()
    {
        fixed (byte* memory = new byte[0x300])
        {
            byte** objects = (byte**)(memory + 0x40);
            byte** data = Build(memory, [5, 7, 9, 11, 13, 15, 17, 19, 21, 23]);
            for (var i = 0; i < 10; i++) data[i] = objects[i];
            Assert.Equal((nint)objects[5], (nint)ObjectById.Find(data, 10, 15));
            // The object at the remembered place changes its id: its memory is not trusted, the array is walked again, and 15 is nowhere now.
            *(int*)(objects[5] + 8) = 99;
            Assert.Equal((nint)objects[0], (nint)ObjectById.Find(data, 10, 15));
            // Id 15 appears at an earlier place instead: found there, and remembered there.
            *(int*)(objects[2] + 8) = 15;
            Assert.Equal((nint)objects[2], (nint)ObjectById.Find(data, 10, 15));
            Assert.Equal((nint)objects[2], (nint)ObjectById.Find(data, 10, 15));
            // A shorter view of the same array is another array to the memory: still found by the walk.
            Assert.Equal((nint)objects[2], (nint)ObjectById.Find(data, 3, 15));
            Assert.Equal((nint)objects[0], (nint)ObjectById.Find(data, 10, 5));
        }
    }

    [Fact]
    public unsafe void APlaceRememberedForOneArrayIsNotUsedForAnother()
    {
        fixed (byte* memory = new byte[0x300])
        {
            byte** objects = (byte**)(memory + 0x40);
            byte** first = Build(memory, [5, 7, 9, 11, 13, 15, 17, 19, 21, 23]);
            byte** second = (byte**)(memory + 0x260);
            for (var i = 0; i < 6; i++) first[i] = objects[i];
            second[0] = objects[6];
            second[1] = objects[7];
            second[2] = objects[8];
            Assert.Equal((nint)objects[3], (nint)ObjectById.Find(first, 6, 11));
            Assert.Equal((nint)objects[8], (nint)ObjectById.Find(second, 3, 21));
            Assert.Equal((nint)objects[6], (nint)ObjectById.Find(second, 3, 11)); // 11 is not in the second array: its first object
            Assert.Equal((nint)objects[3], (nint)ObjectById.Find(first, 6, 11)); // and still where it was in the first
        }
    }
}
