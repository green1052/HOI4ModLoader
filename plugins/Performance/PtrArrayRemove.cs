using System.Numerics;
using System.Runtime.Intrinsics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The removal of a pointer from an array of them (the data at +0, the size at +0xC) finds the first place holding
/// it, then walks the rest, moving every other pointer down, and gives how many went out. Here the first place is
/// looked for two pointers at a time; the rest is the game's own walk. Every occurrence goes out.
/// </summary>
internal sealed unsafe class PtrArrayRemove
{
    [Function(CallingConventions.Microsoft)] internal delegate int RemoveFn(nint array, nint target);

    private IHook<RemoveFn>? _remove;

    internal void Install(Logger log)
    {
        Part.Try(log, "the pointer array's remove", () => _remove = Patches.Hook<RemoveFn>(Sig.Find(Signatures.PtrArrayRemove), Remove));
    }

    private int Remove(nint array, nint target) => RemoveAll((byte*)array, (byte*)*(nint*)target);

    /// <summary>How many copies of <paramref name="needle"/> went out of the array; 0 when there were none or none to speak of.</summary>
    internal static int RemoveAll(byte* array, byte* needle)
    {
        var count = *(int*)(array + 0x0C);
        if (count <= 0) return 0;
        var data = *(byte***)(array);
        var first = First(data, count, needle);
        if (first >= count) return 0;
        var destination = first;
        for (var source = first + 1; source < count; source++)
        {
            var pointer = data[source];
            if (pointer != needle) data[destination++] = pointer;
        }
        var removed = count - destination;
        if (removed > 0) *(int*)(array + 0x0C) = destination;
        return removed > 0 ? removed : 0;
    }

    /// <summary>The first place holding <paramref name="needle"/> in <paramref name="data"/>, two at a time; the count when there is none.</summary>
    internal static int First(byte** data, int count, byte* needle)
    {
        var wanted = Vector128.Create((nint)needle);
        var pointers = (nint*)data;
        var i = 0;
        for (; i + 2 <= count; i += 2)
        {
            var mask = Vector128.Equals(Vector128.LoadUnsafe(ref pointers[i]), wanted).ExtractMostSignificantBits();
            if (mask != 0) return i + BitOperations.TrailingZeroCount(mask);
        }
        if (i < count && pointers[i] == (nint)needle) return i;
        return count;
    }
}
