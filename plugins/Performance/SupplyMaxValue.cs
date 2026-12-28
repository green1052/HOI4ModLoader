using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The greatest of the values (0x78) of the nodes a list of provinces maps to: each province's key (the int at
/// 0xA4) is looked for among the supply system's (key, node index) pairs with the game's own search (the first pair
/// whose key is not less), and the node's value counts when its index is not -1. The game reads the pairs, their
/// count and the nodes again for every province; here they are read once.
/// </summary>
internal sealed unsafe class SupplyMaxValue
{
    [Function(CallingConventions.Microsoft)] private delegate long* GreatestFn(byte* self, long* result, byte* list);
    private IHook<GreatestFn>? _hook;

    internal void Install(Logger log) =>
        Part.Try(log, "the supply's greatest node value", () =>
        {
            _hook = Patches.Hook<GreatestFn>(Sig.Find(Signatures.SupplyGreatestNodeValue), Greatest);
            _hook.Activate();
        });

    private long* Greatest(byte* self, long* result, byte* list)
    {
        if (self == null || result == null || list == null) return _hook!.OriginalFunction(self, result, list);
        *result = Greatest(*(byte**)(self + 0x80), list);
        return result;
    }

    /// <summary>The greatest value over the list's provinces; 0 for a list without provinces or a system without pairs.</summary>
    internal static long Greatest(byte* system, byte* list)
    {
        var count = *(int*)(list + 0x24);
        var provinces = (byte**)*(nint*)(list + 0x18);
        var pairs = (int*)*(nint*)(system + 0x2C0);
        var total = *(int*)(system + 0x2CC);
        var nodes = *(byte**)(system + 0xB8);
        long best = 0;
        for (var i = 0; i < count; i++)
        {
            var key = *(int*)(provinces[i] + 0xA4);
            // The first pair whose key is not less than the province's, as the game's halving finds it.
            var low = 0;
            var remaining = total;
            while (remaining > 0)
            {
                var half = remaining >> 1;
                var middle = low + half;
                if (pairs[2 * middle] < key) { low = middle + 1; remaining -= half + 1; }
                else remaining = half;
            }
            if (low == total || pairs[2 * low] != key) continue;
            var index = pairs[2 * low + 1];
            if (index == -1) continue;
            var value = *(long*)(nodes + index * 0xE8L + 0x78);
            if (value > best) best = value;
        }
        return best;
    }
}
