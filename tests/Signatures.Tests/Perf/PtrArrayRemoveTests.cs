using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The pointer array's removal on paper: the first place looked for two at a time, every occurrence moved out, the count kept when nothing went.</summary>
public class PtrArrayRemoveTests
{
    [Fact]
    public unsafe void TheFirstPlaceIsFoundAtEveryPositionAndTheCountWhenThereIsNone()
    {
        var pointers = new nint[40];
        for (var i = 0; i < pointers.Length; i++) pointers[i] = 0x1000 + i;
        fixed (nint* data = pointers)
        {
            for (var length = 1; length <= 40; length++)
                for (var i = 0; i < length; i++) Assert.Equal(i, PtrArrayRemove.First((byte**)data, length, (byte*)pointers[i]));
            Assert.Equal(0, PtrArrayRemove.First((byte**)data, 0, (byte*)0x1000)); // nothing to look at: the count
            Assert.Equal(40, PtrArrayRemove.First((byte**)data, 40, (byte*)0x2000));
        }
    }

    [Fact]
    public unsafe void EveryOccurrenceGoesOutAndNothingChangesWhenThereIsNone()
    {
        fixed (byte* memory = new byte[0x100])
        {
            nint* data = (nint*)(memory + 0x20);
            var array = memory;
            *(nint*)(array) = (nint)data;
            *(int*)(array + 0x0C) = 6;
            var a = (byte*)0x11; var b = (byte*)0x22; var c = (byte*)0x33;
            data[0] = (nint)a; data[1] = (nint)b; data[2] = (nint)a; data[3] = (nint)c; data[4] = (nint)a; data[5] = (nint)b;
            Assert.Equal(0, PtrArrayRemove.RemoveAll(array, (byte*)0x44));
            Assert.Equal(6, *(int*)(array + 0x0C));
            Assert.Equal(3, PtrArrayRemove.RemoveAll(array, a));
            Assert.Equal(3, *(int*)(array + 0x0C));
            Assert.Equal((nint)b, data[0]);
            Assert.Equal((nint)c, data[1]);
            Assert.Equal((nint)b, data[2]);
            Assert.Equal(0, PtrArrayRemove.RemoveAll(array, a));
            Assert.Equal(2, PtrArrayRemove.RemoveAll(array, b));
            Assert.Equal(1, *(int*)(array + 0x0C));
            Assert.Equal((nint)c, data[0]);
            *(int*)(array + 0x0C) = 0;
            Assert.Equal(0, PtrArrayRemove.RemoveAll(array, c));
            *(int*)(array + 0x0C) = -1;
            Assert.Equal(0, PtrArrayRemove.RemoveAll(array, c));
            Assert.Equal(-1, *(int*)(array + 0x0C));
        }
    }
}
