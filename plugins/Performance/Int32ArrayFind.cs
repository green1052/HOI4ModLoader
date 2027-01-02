using System.Numerics;
using System.Runtime.Intrinsics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The game state's find in an array of ints (the array at +0x340, the count at +0x34C) for a target walks the array
/// one int at a time and gives the target itself for an empty array and 0 when the target is not there. Here the
/// array is read eight ints at a time, then four, then one.
/// </summary>
internal sealed unsafe class Int32ArrayFind
{
    [Function(CallingConventions.Microsoft)] internal delegate int FindFn(nint self, int target);

    private const int Array = 0x340, Count = 0x34C;
    private IHook<FindFn>? _find;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game state's find in an int array", () => _find = Patches.Hook<FindFn>(Sig.Find(Signatures.GsFindInt32Arr), Find));
    }

    private int Find(nint self, int target) => FindIn((byte*)self, target);

    /// <summary>The index of the target in the array, the target itself when the array is empty, 0 when it is not there.</summary>
    internal static int FindIn(byte* self, int target)
    {
        var count = *(int*)(self + Count);
        if (count == 0) return target;
        if (count > 0)
        {
            var found = Index((int*)(*(nint*)(self + Array)), count, target);
            if (found >= 0) return found;
        }
        return 0;
    }

    /// <summary>The first index of the target in <paramref name="data"/>, eight ints at a time, then four, then one; -1 when it is not there.</summary>
    internal static int Index(int* data, int count, int target)
    {
        var wanted = Vector128.Create(target);
        var i = 0;
        for (; i + 8 <= count; i += 8)
        {
            var first = Vector128.Equals(Vector128.LoadUnsafe(ref data[i]), wanted).ExtractMostSignificantBits();
            if (first != 0) return i + (BitOperations.TrailingZeroCount(first));
            var second = Vector128.Equals(Vector128.LoadUnsafe(ref data[i + 4]), wanted).ExtractMostSignificantBits();
            if (second != 0) return i + 4 + (BitOperations.TrailingZeroCount(second));
        }
        if (i + 4 <= count)
        {
            var mask = Vector128.Equals(Vector128.LoadUnsafe(ref data[i]), wanted).ExtractMostSignificantBits();
            if (mask != 0) return i + (BitOperations.TrailingZeroCount(mask));
            i += 4;
        }
        for (; i < count; i++)
            if (data[i] == target) return i;
        return -1;
    }
}
