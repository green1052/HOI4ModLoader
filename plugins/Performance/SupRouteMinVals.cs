using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A country's supply routes (24-byte entries) each name a node and a value: every node is marked as touched, and
/// the value at +0x38 of it is brought down to the route's value when it is greater, or when it is the sentinel
/// the game writes for "no value" yet. The game asks a function for the sentinel at every route and stores it into
/// a local first; here it is read once from the code.
/// </summary>
internal sealed unsafe class SupRouteMinVals
{
    [Function(CallingConventions.Microsoft)] internal delegate void MinFn(nint self);

    private static long _sentinel;
    private IHook<MinFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the supply routes' least values", () =>
    {
        var at = Sig.Find(Signatures.SupRouteMinVals);
        _sentinel = Read(at);
        _hook = Patches.Hook<MinFn>(at, self => Minimums(self, _sentinel));
    });

    /// <summary>
    /// Every route (at +0x218 of the object at +0x80 of <paramref name="self"/>, their count at +0x224): its node
    /// (the pointer at +8) has its byte at +0x1E set, and the node's value at +0x38 is replaced by the route's value
    /// (at +0x10) when it is the <paramref name="sentinel"/> or greater than the route's.
    /// </summary>
    internal static void Minimums(nint self, long sentinel)
    {
        var sub = *(nint*)(self + 0x80);
        var route = (byte*)(*(nint*)(sub + 0x218));
        var end = route + (long)*(int*)(sub + 0x224) * 24;
        for (; route != end; route += 24)
        {
            var node = (byte*)(*(nint*)(route + 8));
            var value = *(long*)(route + 0x10);
            node[0x1E] = 1;
            var current = *(long*)(node + 0x38);
            if (current == sentinel || current > value) *(long*)(node + 0x38) = value;
        }
    }

    // neg rdx; mov rax,rcx; mov [rcx],rdx; ret: the function that gives the sentinel as the negation of its argument.
    private static readonly byte[] Negate = [0x48, 0xF7, 0xDA, 0x48, 0x8B, 0xC1, 0x48, 0x89, 0x11, 0xC3];

    /// <summary>
    /// The sentinel the least values at <paramref name="at"/> compare with: the negation of what the call at +0x56 is
    /// given (mov edx,imm32 at +0x4D), through a function that only negates.
    /// </summary>
    internal static long Read(nint at)
    {
        var given = at + 0x4D;
        var call = at + 0x56;
        if (*(byte*)given != 0xBA || *(byte*)call != 0xE8) throw new InvalidOperationException("the supply routes' least values do not compare with a negated constant where expected");
        var negate = call + 5 + *(int*)(call + 1);
        if (!new ReadOnlySpan<byte>((void*)negate, Negate.Length).SequenceEqual(Negate)) throw new InvalidOperationException("the supply routes' least values are not compared with a negated constant");
        return -(long)*(uint*)(given + 1);
    }
}
