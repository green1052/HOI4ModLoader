using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The locked removal on paper: every copy swapped out for the last one still in, the lock taken and given back as the game does, nothing touched when the pointer is not there.</summary>
public class LockedPtrRemoveTests
{
    [Fact]
    public unsafe void EveryCopyIsSwappedOutAndTheLockIsTakenAndGivenBack()
    {
        fixed (byte* memory = new byte[0x100])
        {
            nint* data = (nint*)(memory + 0x20);
            var array = memory;
            *(nint*)array = (nint)data;
            *(int*)(array + 0x0C) = 7;
            var a = (byte*)0x11; var b = (byte*)0x22; var c = (byte*)0x33; var d = (byte*)0x44;
            data[0] = (nint)a; data[1] = (nint)b; data[2] = (nint)a; data[3] = (nint)c; data[4] = (nint)a; data[5] = (nint)b; data[6] = (nint)d;
            Assert.True(LockedPtrRemove.SwapOut(array, b));
            // The first b (place 1) is swapped for the last (d), then the second b (place 5) for the last still in (a, place 4); d and c and the two a stay.
            Assert.Equal(5, *(int*)(array + 0x0C));
            Assert.Equal((nint)a, data[0]);
            Assert.Equal((nint)d, data[1]);
            Assert.Equal((nint)a, data[2]);
            Assert.Equal((nint)c, data[3]);
            Assert.Equal((nint)a, data[4]);
            Assert.True(LockedPtrRemove.SwapOut(array, a));
            Assert.Equal(2, *(int*)(array + 0x0C));
            Assert.False(LockedPtrRemove.SwapOut(array, a));
            Assert.Equal(2, *(int*)(array + 0x0C));
            Assert.False(LockedPtrRemove.SwapOut(array, (byte*)0x99));
            *(int*)(array + 0x0C) = 0;
            Assert.False(LockedPtrRemove.SwapOut(array, d));

            // The lock: taken, the removal, then the unlock only when the lock says it locked.
            var events = new List<string>();
            var takeLock = LockedPtrRemove.Lock;
            var unlock = LockedPtrRemove.Unlock;
            LockedPtrRemove.Lock = locked => { *(byte*)locked = 1; events.Add("lock"); };
            LockedPtrRemove.Unlock = mutex => events.Add($"unlock {mutex}");
            LockedPtrRemove.Mutex = (nint)0x77;
            try
            {
                LockedPtrRemove.Lock((nint)memory);
                LockedPtrRemove.Unlock(LockedPtrRemove.Mutex);
                Assert.Equal<string>(["lock", "unlock 119"], events);
            }
            finally { LockedPtrRemove.Lock = takeLock; LockedPtrRemove.Unlock = unlock; }
        }
    }
}
