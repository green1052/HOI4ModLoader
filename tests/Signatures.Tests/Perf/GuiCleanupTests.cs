using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The GUI's sweep on paper: a GUI marked for it compacts its two widget lists, destroys the marked widgets of the
/// second, and passes over what is not there instead of following it.
/// </summary>
public class GuiCleanupTests
{
    private const int After = 0xB8, SecondList = 0xE8, SecondCount = 0xF4, FirstList = 0x100, FirstCount = 0x10C, Busy = 0x161, Dirty = 0x162;
    private const int WidgetFlags = 0x75, Deleted = 4;

    private static int _destroyed;
    private static uint _flags;

    [UnmanagedCallersOnly]
    private static void Destroy(nint widget, uint flags)
    {
        _destroyed++;
        _flags = flags;
    }

    /// <summary>A widget of 0x80 bytes with a vtable whose slot 7 destroys it, marked deleted or not.</summary>
    private static unsafe nint Widget(bool deleted, bool withDtor = true)
    {
        var widget = (nint)NativeMemory.AllocZeroed(0x80);
        var table = (nint)NativeMemory.AllocZeroed(0x40);
        if (withDtor) *(nint*)(table + 0x38) = (nint)(delegate* unmanaged<nint, uint, void>)&Destroy;
        *(nint*)widget = table;
        *(byte*)(widget + WidgetFlags) = deleted ? (byte)Deleted : (byte)0;
        return widget;
    }

    [Fact]
    public unsafe void TheListsAreCompactedAndTheMarkedWidgetsOfTheSecondAreDestroyedOnce()
    {
        var gui = (nint)NativeMemory.AllocZeroed(0x180);
        var keep = (nint)NativeMemory.AllocZeroed(0x80);
        var firstDel = Widget(true);
        var secondDel = Widget(true);
        var list1 = stackalloc nint[] { keep, 0, firstDel, 0 };
        var list2 = stackalloc nint[] { keep, secondDel, 0, keep, 0 };
        *(byte*)(gui + Dirty) = 1;
        *(nint*)(gui + After) = (nint)0x1234;
        *(nint*)(gui + FirstList) = (nint)list1;
        *(int*)(gui + FirstCount) = 3;
        *(nint*)(gui + SecondList) = (nint)list2;
        *(int*)(gui + SecondCount) = 4;
        var posts = 0;
        var busyAtTheAfterStep = (byte)7;
        _destroyed = 0;

        GuiCleanup.Sweep(gui, g =>
        {
            Assert.Equal((nint)0x1234, g);
            busyAtTheAfterStep = *(byte*)(gui + Busy);    // still busy while the after-step runs
            posts++;
        }, (w, f) => ((delegate* unmanaged<nint, uint, void>)(&Destroy))(w, f));

        Assert.Equal(1, posts);
        Assert.Equal((byte)1, busyAtTheAfterStep);          // busy while the after-step runs
        Assert.Equal(1, _destroyed);                  // only the second list destroys
        Assert.Equal(1u, _flags);
        Assert.Equal(1, *(int*)(gui + FirstCount));   // the two nulls and the marked one are gone
        Assert.Equal((nint)keep, list1[0]);
        Assert.Equal(2, *(int*)(gui + SecondCount));
        Assert.Equal((nint)keep, list2[0]);
        Assert.Equal((nint)keep, list2[1]);
        Assert.Equal((nint)0, list2[2]);              // the destroyed widget's place was cleared first
        Assert.Equal((byte)0, *(byte*)(gui + Busy));  // busy until the after-step is over
        Assert.Equal((byte)0, *(byte*)(gui + Dirty));
    }

    [Fact]
    public unsafe void NothingHappensWhileNotMarkedOrBusyAndAMissingListIsClearedOrLeft()
    {
        var gui = (nint)NativeMemory.AllocZeroed(0x180);
        var posts = 0;
        GuiCleanup.PostFn after = _ => posts++;
        GuiCleanup.Sweep(gui, after, (_, _) => { });
        Assert.Equal(0, posts);                                   // not marked
        *(byte*)(gui + Dirty) = 1;
        *(byte*)(gui + Busy) = 1;
        GuiCleanup.Sweep(gui, after, (_, _) => { });
        Assert.Equal(0, posts);                                   // busy
        *(byte*)(gui + Busy) = 0;

        *(int*)(gui + FirstCount) = 3;                            // a first list that is not there: its count is cleared
        GuiCleanup.Sweep(gui, after, (_, _) => { });
        Assert.Equal(1, posts);
        Assert.Equal(0, *(int*)(gui + FirstCount));
        Assert.Equal((byte)0, *(byte*)(gui + Busy));

        *(byte*)(gui + Dirty) = 1;
        *(int*)(gui + SecondCount) = 2;                           // a second list that is not there: the sweep stops there
        GuiCleanup.Sweep(gui, after, (_, _) => { });
        Assert.Equal(2, posts);
        Assert.Equal(0, *(int*)(gui + SecondCount));
    }

    [Fact]
    public unsafe void AWidgetWithoutADestructorIsOnlyDropped()
    {
        var gui = (nint)NativeMemory.AllocZeroed(0x180);
        var noDtor = Widget(true, withDtor: false);
        var list2 = stackalloc nint[] { noDtor };
        *(byte*)(gui + Dirty) = 1;
        *(nint*)(gui + SecondList) = (nint)list2;
        *(int*)(gui + SecondCount) = 1;
        var destroyed = 0;
        GuiCleanup.Sweep(gui, _ => { }, (_, _) => destroyed++);
        Assert.Equal(0, destroyed);
        Assert.Equal(0, *(int*)(gui + SecondCount));
        Assert.Equal((nint)0, list2[0]);
    }
}
