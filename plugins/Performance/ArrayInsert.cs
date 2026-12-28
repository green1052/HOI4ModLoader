using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Some of the game's arrays of 8-byte pairs insert a pair at an index by swapping it along from the end, two
/// 32-bit halves at a time, twice over (the C++ standard library's rotate). Here, when the array has room and the
/// index is within its size, the pairs from the index on move up by one move instead; up to 16 of them go one by
/// one. An array that must grow, or an index out of range, is the game's own.
/// </summary>
internal sealed unsafe class ArrayInsert
{
    [Function(CallingConventions.Microsoft)] internal delegate nint InsertFn(nint array, int index, nint value);

    private const int Cap = 0x08, Size = 0x0C, Most = 4, Near = 16, Window = 0x260, Reach = 32;

    /// <summary>Installs the insert of each array whose far part swaps the pairs along, at most four.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the arrays' insert", () =>
        {
            foreach (var site in Sig.FindAll(Signatures.Pair8Insert, 5).Where(s => Swaps((byte*)s)).Take(Most))
            {
                IHook<InsertFn>? hook = null;
                hook = Patches.Hook<InsertFn>(site, (array, index, value) => Insert((byte*)array, index, (byte*)value) ?? hook!.OriginalFunction(array, index, value));
            }
        });
    }

    /// <summary>
    /// Inserts <paramref name="value"/>'s pair at <paramref name="index"/> of the array when it has room and the
    /// index is within its size: where the pair was put. Null when the game's own insert is to run.
    /// </summary>
    internal static nint? Insert(byte* array, int index, byte* value)
    {
        var size = *(int*)(array + Size);
        if (size >= *(int*)(array + Cap) || (uint)index > (uint)size) return null;
        var data = *(byte**)array;
        var count = size - index;
        if (count <= Near)
            for (var k = size; k > index; k--) ((ulong*)data)[k] = ((ulong*)data)[k - 1];
        else
            Buffer.MemoryCopy(data + 8L * index, data + 8L * (index + 1), 8L * count, 8L * count);
        *(ulong*)(data + 8L * index) = *(ulong*)value;
        *(int*)(array + Size) = size + 1;
        return (nint)(data + 8L * index);
    }

    /// <summary>
    /// Whether the insert at <paramref name="root"/> swaps the pairs along in its far part (the jump at +0x20):
    /// there, within 0x260 bytes of the root, <c>sub r10,8</c> with <c>mov r8d,[r10+4]</c> 4 to 31 bytes after it.
    /// </summary>
    internal static bool Swaps(byte* root)
    {
        var far = root + 0x26 + *(int*)(root + 0x22);
        var end = root + Window;
        for (var p = far; p + 36 <= end; p++)
        {
            if (p[0] != 0x49 || p[1] != 0x83 || p[2] != 0xEA || p[3] != 0x08) continue;
            for (var j = 4; j + 4 <= Reach; j++)
                if (p[j] == 0x41 && p[j + 1] == 0x8B && p[j + 2] == 0x42 && p[j + 3] == 0x04) return true;
        }
        return false;
    }
}
