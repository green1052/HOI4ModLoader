using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The 2D object's deletion on paper: slot 12 first, the list re-read after the unregistering, the two other lists, the destroy or the queue, a second deletion ignored.</summary>
public class TwoDObjectDeleteTests
{
    private static readonly List<(int Slot, nint Self, uint Arg)> Calls = [];

    [UnmanagedCallersOnly] private static void Slot12(nint self) => Calls.Add((12, self, 0));
    [UnmanagedCallersOnly] private static void Slot9(nint self, uint flag) => Calls.Add((9, self, flag));

    private static unsafe nint* Object(byte* memory, int at)
    {
        var vtable = (nint*)(memory + 0x140);
        vtable[9] = (nint)(delegate* unmanaged<nint, uint, void>)&Slot9;
        vtable[12] = (nint)(delegate* unmanaged<nint, void>)&Slot12;
        var obj = memory + at;
        *(nint*)obj = (nint)vtable;
        return (nint*)obj;
    }

    [Fact]
    public unsafe void ADeletionUnregistersTakesOutAndDestroysADeferredOneIsQueuedAndASecondOneIsIgnored()
    {
        fixed (byte* memory = new byte[0x700])
        {
            Calls.Clear();
            var manager = memory;
            var obj = Object(memory, 0x200);
            var other = Object(memory, 0x360);
            var list = (nint*)(memory + 0x620);
            *(nint*)(manager + 0x110) = (nint)list;
            *(int*)(manager + 0x11C) = 3;
            list[0] = (nint)other; list[1] = (nint)obj; list[2] = (nint)other;
            var first = (nint*)(memory + 0x640);
            *(nint*)(manager + 0x68) = (nint)first;
            *(int*)(manager + 0x74) = 2;
            first[0] = (nint)obj; first[1] = (nint)other;
            var second = (nint*)(memory + 0x660);
            *(nint*)(manager + 0x50) = (nint)second;
            *(int*)(manager + 0x5C) = 1;
            second[0] = (nint)obj;
            *(ulong*)((byte*)obj + 0x148) = 0x1234;
            var queue = 0;
            nint unregistered = 0;
            var unregister = TwoDObjectDelete.Unregister;
            var push = TwoDObjectDelete.Push;
            TwoDObjectDelete.Unregister = o => { unregistered = o; list[0] = (nint)other; }; // the game's unregistering may move the list
            nint thirdAddress = (nint)(memory + 0x4C0);
            TwoDObjectDelete.Push = (q, o) => queue = (int)(*(nint*)o == thirdAddress ? 1 : 2); // the queued pointer is the third object's
            try
            {
                TwoDObjectDelete.Delete(manager, (byte*)obj, 0);
                Assert.Equal<(int, nint, uint)>([(12, (nint)obj, 0u), (9, (nint)obj, 1u)], Calls);
                Assert.Equal((nint)obj, unregistered);
                Assert.Equal(2, *(int*)(manager + 0x11C));
                Assert.Equal((nint)other, list[1]); // the last one moved into its place
                Assert.Equal(1, *(int*)(manager + 0x74));
                Assert.Equal((nint)other, first[0]);
                Assert.Equal(0, *(int*)(manager + 0x5C));
                Assert.Equal(0UL, *(ulong*)((byte*)obj + 0x148));

                // Deferred: marked, queued, not destroyed, and the lists left alone.
                Calls.Clear();
                var third = Object(memory, 0x4C0);
                TwoDObjectDelete.Delete(manager, (byte*)third, 1);
                Assert.Equal<(int, nint, uint)>([(12, (nint)third, 0u)], Calls);
                Assert.Equal(1, ((byte*)third)[0x145]);
                Assert.Equal(1, queue);
                Assert.Equal(2, *(int*)(manager + 0x11C));

                // A second deletion of the same object does nothing.
                Calls.Clear();
                TwoDObjectDelete.Delete(manager, (byte*)third, 0);
                Assert.Empty(Calls);
                Assert.Equal(2, *(int*)(manager + 0x11C));
            }
            finally { TwoDObjectDelete.Unregister = unregister; TwoDObjectDelete.Push = push; }
        }
    }
}
