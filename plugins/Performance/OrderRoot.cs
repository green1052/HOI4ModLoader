using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// An order keeps its root group (at +0x20) and its parent group (at +0x18), marked out of date (the byte at +0x28)
/// until they are asked for. The game asks under the order's write lock and then its read lock. Here the group is
/// read without any lock while the order is not out of date, no writer holds the lock and nobody refreshes an order
/// of the same stripe (a version counter shared by one order in 64); otherwise the game's locks are taken as before.
/// </summary>
internal sealed unsafe class OrderRoot
{
    [Function(CallingConventions.Microsoft)] internal delegate nint GroupFn(nint order);
    /// <summary>A game function the read calls: the lock's write lock, the order's update, or the lock's write unlock.</summary>
    internal delegate void Act(nint at);

    private const int Book = 0x10, Parent = 0x18, Root = 0x20, Dirty = 0x28, Stripes = 64;

    // One version counter per stripe, each on a cache line of its own, all starting at zero.
    private static readonly ulong* Versions = Zeroed();

    private static ulong* Zeroed()
    {
        var versions = (ulong*)NativeMemory.AlignedAlloc((nuint)(Stripes * sizeof(ulong)), sizeof(ulong));
        new Span<ulong>(versions, Stripes).Clear();
        return versions;
    }

    private IHook<GroupFn>[] _hooks = [];

    /// <summary>Installs the reads of the root group and of the parent group: they share the lock and the update, so both are found first.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the orders' root and parent groups", () =>
        {
            var root = Sig.Find(Signatures.OrderRootGroup);
            var parent = Sig.Find(Signatures.OrderParentGroup);
            var write = Game(Call(root, 0x28));
            var update = Game(Call(root, 0x30));
            var unwrite = Game(Call(root, 0x3E));
            if (Call(parent, 0x1A) != Call(root, 0x28) || Call(parent, 0x22) != Call(root, 0x30))
                throw new InvalidOperationException("the parent group is not kept with the root group's lock and update");
            _hooks =
            [
                Patches.Hook<GroupFn>(root, order => Read(order, Root, write, update, unwrite)),
                Patches.Hook<GroupFn>(parent, order => Read(order, Parent, write, update, unwrite)),
            ];
        });
    }

    private static Act Game(nint target) => at => ((delegate* unmanaged<nint, void>)target)(at);

    /// <summary>The stripe an order belongs to: one in 64 by its address.</summary>
    internal static int Stripe(nint order) => (int)(((ulong)order >> 6) & (Stripes - 1));

    /// <summary>The version counter of the order's stripe: odd while one of it is refreshed.</summary>
    internal static ulong Version(nint order) => Volatile.Read(ref Versions[Stripe(order)]);

    /// <summary>The target of the <c>call rel32</c> at <paramref name="at"/> + <paramref name="offset"/>.</summary>
    private static nint Call(nint at, int offset)
    {
        var code = (byte*)at + offset;
        if (*code != 0xE8) throw new InvalidOperationException($"no call at +{offset:X}");
        return at + offset + 5 + *(int*)(code + 1);
    }

    /// <summary>
    /// The pointer at <paramref name="slot"/> of <paramref name="order"/>: without a lock while its stripe's version is
    /// even (nobody refreshes), it is not out of date and the lock's writer count (at +4 of the book) is zero; else under
    /// the write lock, refreshed first when out of date, with the version made odd around the refresh.
    /// </summary>
    internal static nint Read(nint order, int slot, Act write, Act update, Act unwrite)
    {
        ref var version = ref Versions[Stripe(order)];
        var book = order + Book;
        ref var writers = ref *(int*)(book + 4);
        ref var dirty = ref *(byte*)(order + Dirty);
        var seen = Volatile.Read(ref version);
        if ((seen & 1) == 0 && Volatile.Read(ref dirty) == 0 && Volatile.Read(ref writers) == 0)
        {
            var value = Volatile.Read(ref *(nint*)(order + slot));
            if (Volatile.Read(ref version) == seen && Volatile.Read(ref dirty) == 0 && Volatile.Read(ref writers) == 0) return value;
        }
        write(book);
        if (Volatile.Read(ref dirty) != 0)
        {
            Interlocked.Increment(ref Unsafe.As<ulong, long>(ref version));
            update(order);
            Interlocked.Increment(ref Unsafe.As<ulong, long>(ref version));
        }
        var result = Volatile.Read(ref *(nint*)(order + slot));
        unwrite(book);
        return result;
    }
}
