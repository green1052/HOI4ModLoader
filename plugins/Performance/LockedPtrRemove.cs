using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The locked removal of a pointer from an array (the data at +0, the size at +0xC): under the game's lock, every
/// copy of the pointer is swapped out for the last one still in, from the first place holding it (looked for two at a
/// time) on; true when anything went out. The lock and unlock are the game's own, read from the code.
/// </summary>
internal sealed unsafe class LockedPtrRemove
{
    [Function(CallingConventions.Microsoft)] internal delegate bool RemoveFn(nint array, nint needle);
    [Function(CallingConventions.Microsoft)] internal delegate void LockFn(nint locked);
    [Function(CallingConventions.Microsoft)] internal delegate void UnlockFn(nint mutex);

    private IHook<RemoveFn>? _remove;

    /// <summary>The game's lock (of a byte that says whether it locked) and unlock (of a mutex), and the mutex's address.</summary>
    internal static LockFn Lock = null!;
    internal static UnlockFn Unlock = null!;
    internal static nint Mutex;

    internal void Install(Logger log)
    {
        Part.Try(log, "the locked pointer removal", () =>
        {
            var at = Sig.Find(Signatures.LockedPtrRemove);
            Lock = Patches.Function<LockFn>(Call(at, 0x15));
            Unlock = Patches.Function<UnlockFn>(Call(at, 0x76));
            // lea rcx,[mutex] right before the unlock.
            var lea = (byte*)at + 0x6F;
            if (*lea != 0x48 || lea[1] != 0x8D || lea[2] != 0x0D) throw new InvalidOperationException("the mutex is not named where it was expected");
            Mutex = (nint)(lea + 7 + *(int*)(lea + 3));
            _remove = Patches.Hook<RemoveFn>(at, (array, needle) => Remove((byte*)array, (byte*)needle));
        });
    }

    private static nint Call(nint at, int offset)
    {
        var call = (byte*)at + offset;
        if (*call != 0xE8) throw new InvalidOperationException($"the call at +{offset:X} is not where it was expected");
        return (nint)(call + 5 + *(int*)(call + 1));
    }

    private static bool Remove(byte* array, byte* needle)
    {
        var locked = 0;
        Lock((nint)(&locked));
        var removed = SwapOut(array, needle);
        if (locked != 0) Unlock(Mutex);
        return removed;
    }

    /// <summary>Swaps every copy of <paramref name="needle"/> out of the array for the last one still in: whether anything went out.</summary>
    internal static bool SwapOut(byte* array, byte* needle)
    {
        var count = *(int*)(array + 0x0C);
        if (count <= 0) return false;
        var data = *(byte***)(array);
        var index = PtrArrayRemove.First(data, count, needle);
        if (index >= count) return false;
        var end = count;
        while (index < end)
        {
            if (data[index] == needle)
            {
                end--;
                data[index] = data[end];
            }
            else
            {
                index++;
                if (index < end) index += PtrArrayRemove.First(data + index, end - index, needle);
            }
        }
        *(int*)(array + 0x0C) = end;
        return true;
    }
}
