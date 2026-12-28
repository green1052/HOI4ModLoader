using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// How many planes a country's air bases hold: the game asks each wing group through a call that adds up its wings'
/// counts. Here every wing's count is read in one pass, four at a time.
/// </summary>
internal sealed unsafe class AirBaseCount
{
    [Function(CallingConventions.Microsoft)] internal delegate int CountFn(nint self);

    private IHook<CountFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the air bases' plane count", () => _hook = Patches.Hook<CountFn>(Sig.Find(Signatures.AirBaseCount), Sum));

    /// <summary>
    /// The planes in the bases at +0x48 (their count at +0x54): each base's wing groups at +0xB8 (the count at +0xC4)
    /// hold wings at +0x28 (the count at +0x34), each with its count of planes at +0x7C.
    /// </summary>
    internal static int Sum(nint self)
    {
        var sum = 0;
        var bases = (nint*)(*(nint*)(self + 0x48));
        for (int b = 0, nBases = *(int*)(self + 0x54); b < nBases; b++)
        {
            var airBase = (byte*)bases[b];
            var groups = (nint*)(*(nint*)(airBase + 0xB8));
            for (int g = 0, nGroups = *(int*)(airBase + 0xC4); g < nGroups; g++)
            {
                var group = (byte*)groups[g];
                var wings = (nint*)(*(nint*)(group + 0x28));
                var nWings = *(int*)(group + 0x34);
                var w = 0;
                for (; w + 3 < nWings; w += 4)
                {
                    sum += *(int*)((byte*)wings[w] + 0x7C);
                    sum += *(int*)((byte*)wings[w + 1] + 0x7C);
                    sum += *(int*)((byte*)wings[w + 2] + 0x7C);
                    sum += *(int*)((byte*)wings[w + 3] + 0x7C);
                }
                for (; w < nWings; w++) sum += *(int*)((byte*)wings[w] + 0x7C);
            }
        }
        return sum;
    }
}
