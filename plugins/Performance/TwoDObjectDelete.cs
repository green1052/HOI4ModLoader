using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A 2D object's deletion (its manager, the object, deferred) calls the object's slot 12, then unless deferred
/// unregisters it and takes it out of the manager's list (the array at +0x110, the count at +0x11C) with the last
/// one moved into its place, else marks it deferred (+0x145); takes it out of two more lists (+0x68 and +0x50), clears
/// its 8 bytes at +0x148 and destroys it through slot 9, or queues it (+0x10) when deferred. Here the list searches
/// are two at a time, and after the unregister the list is read again as the game reads it.
/// </summary>
internal sealed unsafe class TwoDObjectDelete
{
    [Function(CallingConventions.Microsoft)] internal delegate void DeleteFn(nint manager, nint obj, byte defer);
    /// <summary>The manager's unregistering of a 2D object, and its queueing of one.</summary>
    [Function(CallingConventions.Microsoft)] internal delegate void UnregisterFn(nint obj);
    [Function(CallingConventions.Microsoft)] internal delegate void PushFn(nint queue, nint obj);

    private const int List = 0x110, Count = 0x11C, Deferred = 0x145, Manager = 0x148;
    private IHook<DeleteFn>? _delete;

    /// <summary>The manager's unregistering and queueing, read from the deletion's code.</summary>
    internal static UnregisterFn Unregister = null!;
    internal static PushFn Push = null!;

    internal void Install(Logger log)
    {
        Part.Try(log, "the 2D object's deletion", () =>
        {
            var at = Sig.Find(Signatures.TwoDObjectDelete);
            var unregister = Call(at, 0xDD);
            var push = Call(at, 0x17B);
            Unregister = Patches.Function<UnregisterFn>(unregister);
            Push = Patches.Function<PushFn>(push);
            _delete = Patches.Hook<DeleteFn>(at, (manager, obj, defer) => Delete((byte*)manager, (byte*)obj, defer));
        });
    }

    private static nint Call(nint at, int offset)
    {
        var call = (byte*)at + offset;
        if (*call != 0xE8) throw new InvalidOperationException($"the call at +{offset:X} is not where it was expected");
        return (nint)(call + 5 + *(int*)(call + 1));
    }

    /// <summary>Deletes <paramref name="obj"/> as the manager does; an object marked deferred already is left alone, as the game's assert would have it.</summary>
    internal static void Delete(byte* manager, byte* obj, byte defer)
    {
        if (obj == null || obj[Deferred] != 0) return;
        var vtable = *(nint**)obj;
        ((delegate* unmanaged<nint, void>)vtable[12])((nint)obj);

        if (defer == 0)
        {
            var count = *(int*)(manager + Count);
            if (count > 0)
            {
                var list = *(byte***)(manager + List);
                var index = PtrArrayRemove.First(list, count, obj);
                if (index < count)
                {
                    Unregister((nint)obj);
                    var again = *(byte***)(manager + List);
                    var againCount = *(int*)(manager + Count);
                    if (againCount > 0 && again != null)
                    {
                        var at = index < againCount && again[index] == obj ? index : PtrArrayRemove.First(again, againCount, obj);
                        if (at < againCount)
                        {
                            again[at] = again[againCount - 1];
                            *(int*)(manager + Count) = againCount - 1;
                        }
                    }
                }
            }
        }
        else obj[Deferred] = 1;

        PtrArrayRemove.RemoveAll(manager + 0x68, obj);
        PtrArrayRemove.RemoveAll(manager + 0x50, obj);
        *(ulong*)(obj + Manager) = 0;

        if (defer == 0) ((delegate* unmanaged<nint, uint, void>)vtable[9])((nint)obj, 1);
        else Push((nint)(manager + 0x10), (nint)(&obj));
    }
}
