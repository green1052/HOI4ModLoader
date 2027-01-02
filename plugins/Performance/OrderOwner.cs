using System.Runtime.Intrinsics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Which of a list's groups of orders owns an order: the game compares the order with every order of every group one
/// by one; here each group's orders are compared two at a time, and the first group holding the order is given.
/// </summary>
internal sealed unsafe class OrderOwner
{
    [Function(CallingConventions.Microsoft)] internal delegate nint OwnerFn(nint list, nint order);

    private IHook<OwnerFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the orders' groups' owner", () => _hook = Patches.Hook<OwnerFn>(Sig.Find(Signatures.OrderFindOwner), Find));

    /// <summary>
    /// The first group of the list (its groups at +0, their count at +0x0C) whose orders (at +0x210, their count at
    /// +0x21C) hold the order; nothing when none does or the list has no group.
    /// </summary>
    internal static nint Find(nint list, nint order)
    {
        var n = *(int*)(list + 0x0C);
        if (n <= 0) return 0;
        var groups = (nint*)(*(nint*)list);
        var wanted = Vector128.Create(order);
        for (var g = 0; g < n; g++)
        {
            var group = groups[g];
            var m = *(int*)(group + 0x21C);
            if (m <= 0) continue;
            var items = (nint*)(*(nint*)(group + 0x210));
            int i = 0;
            for (; i + 2 <= m; i += 2)
                if (Vector128.Equals(Vector128.LoadUnsafe(ref items[i]), wanted).ExtractMostSignificantBits() != 0) return group;
            if (i < m && items[i] == order) return group;
        }
        return 0;
    }
}
