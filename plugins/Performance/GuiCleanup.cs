using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The GUI's sweep over the widgets marked for deletion: those of the second list are destroyed and the others are
/// compacted. A list that is not there, a place in a list that is not there and a widget without a destructor are
/// passed over where the game would follow them. The second list's pointer and count are read again at every step,
/// as a destructor may change them.
/// </summary>
internal sealed unsafe class GuiCleanup
{
    [Function(CallingConventions.Microsoft)] internal delegate void CleanupFn(nint gui);
    /// <summary>The deleting destructor of a widget (vtable slot 7): <c>(widget, 1)</c>.</summary>
    internal delegate void DtorFn(nint widget, uint flags);
    /// <summary>What the GUI does after its sweep: the object at +0xB8.</summary>
    internal delegate void PostFn(nint gui);

    private const int SecondList = 0xE8, SecondCount = 0xF4, FirstList = 0x100, FirstCount = 0x10C, After = 0xB8;
    private const int Busy = 0x161, Dirty = 0x162, WidgetFlags = 0x75, Deleted = 4;

    /// <summary>Installs the sweep; the call after it is read from the game's own code.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the GUI's sweep of deleted widgets", () =>
        {
            var at = Sig.Find(Signatures.GuiCleanupDeleted);
            var code = (byte*)at;
            if (code[0x95] != 0xE8 || code[0x9A] != 0xC6 || code[0x9B] != 0x83) throw new InvalidOperationException("the GUI's sweep does not end with the call after it");
            var after = at + 0x95 + 5 + *(int*)(code + 0x96);
            Patches.Hook<CleanupFn>(at, gui => Sweep(gui, new PostFn(g => ((delegate* unmanaged<nint, void>)after)(g)), new DtorFn(Destroy)));
        });
    }

    private static void Destroy(nint widget, uint flags) => ((delegate* unmanaged<nint, uint, void>)(*(nint*)(*(nint*)widget + 0x38)))(widget, flags);

    /// <summary>
    /// The sweep of the GUI at <paramref name="gui"/>: nothing while it is not marked for it or busy; else busy,
    /// both lists compacted (the widgets marked deleted of the second destroyed, their places cleared first), then
    /// <paramref name="after"/> is called with the GUI's object at +0xB8, and it is not busy any more.
    /// </summary>
    internal static void Sweep(nint gui, PostFn after, DtorFn destroy)
    {
        if (gui == 0 || *(byte*)(gui + Dirty) == 0 || *(byte*)(gui + Busy) != 0) return;
        *(byte*)(gui + Busy) = 1;
        *(byte*)(gui + Dirty) = 0;

        var first = *(int*)(gui + FirstCount);
        if (first > 0)
        {
            var list = *(nint*)(gui + FirstList);
            if (list == 0) *(int*)(gui + FirstCount) = 0;
            else
            {
                int kept = 0, i;
                for (i = 0; i < first; i++)
                {
                    var widget = *(nint*)(list + i * 8);
                    if (widget == 0 || (*(byte*)(widget + WidgetFlags) & Deleted) != 0) continue;
                    if (kept != i) *(nint*)(list + kept * 8) = widget;
                    kept++;
                }
                if (kept < first) *(int*)(gui + FirstCount) = kept;
            }
        }

        int kept2 = 0, j;
        for (j = 0; j < *(int*)(gui + SecondCount); j++)
        {
            var list = *(nint*)(gui + SecondList);
            if (list == 0) break;
            var widget = *(nint*)(list + j * 8);
            if (widget == 0) continue;
            if ((*(byte*)(widget + WidgetFlags) & Deleted) != 0)
            {
                // The place is cleared before the destructor, so that one looking at the list from inside it sees no widget that is going.
                *(nint*)(list + j * 8) = 0;
                var table = *(nint*)widget;
                if (table != 0 && *(nint*)(table + 0x38) != 0) destroy(widget, 1);
            }
            else
            {
                if (kept2 != j) *(nint*)(list + kept2 * 8) = widget;
                kept2++;
            }
        }
        if (*(int*)(gui + SecondCount) > kept2) *(int*)(gui + SecondCount) = kept2;

        after(*(nint*)(gui + After));
        *(byte*)(gui + Busy) = 0;
    }
}
