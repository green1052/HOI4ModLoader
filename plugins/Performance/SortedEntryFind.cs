using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The find in a sorted array of 12-byte entries (the data at +0, the count at +0xC) keyed by the 8 bytes at +4 of
/// each is a binary search for the first key not below the wanted one (the game divides the length by 12 on the way,
/// which the compiler makes a multiplication), then a last comparison. Here the halving steps by entries and ends
/// with the same comparison.
/// </summary>
internal sealed unsafe class SortedEntryFind
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint array, nint needle);

    private const int Entry = 12, Key = 4;
    private IHook<FindFn>? _find;

    internal void Install(Logger log)
    {
        Part.Try(log, "the sorted entries' find", () => _find = Patches.Hook<FindFn>(Sig.Find(Signatures.SortedEntryFind), Find));
    }

    private nint Find(nint array, nint needle) => (nint)FindIn((byte*)array, *(ulong*)(needle + Key));

    /// <summary>
    /// The entry whose key is the wanted one, the lower bound of the sorted array (the data at +0, the count at +0xC)
    /// when its key is not above the wanted one (so only a key that is there), else the end of the array.
    /// </summary>
    internal static byte* FindIn(byte* array, ulong key)
    {
        var first = *(byte**)(array);
        var count = *(int*)(array + 0x0C);
        var end = first + (long)count * Entry;
        var found = Lower(first, count, key);
        return found != end && *(ulong*)(found + Key) <= key ? found : end;
    }

    /// <summary>The first entry whose key is not below <paramref name="key"/>: the lower bound of the array.</summary>
    internal static byte* Lower(byte* first, int count, ulong key)
    {
        var length = (long)count;
        while (length > 0)
        {
            var half = length >> 1;
            var middle = first + half * Entry;
            if (*(ulong*)(middle + Key) < key)
            {
                first = middle + Entry;
                length -= half + 1;
            }
            else length = half;
        }
        return first;
    }
}