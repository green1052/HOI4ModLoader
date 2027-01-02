using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A front's provinces are gone through from the second front on: a province whose word has its bit 27 set takes the
/// flags of its node (bit 28 when the node's byte at +0x30 is set, bit 29 when its byte at +0x31 is), the front's two
/// counts say how many did, and a front with any of the second goes into the list at +0x118, which grows as the game's
/// lists do. The game works the flags out with single-bit instructions; here with masks.
/// </summary>
internal sealed unsafe class FrontFlags
{
    [Function(CallingConventions.Microsoft)] internal delegate void UpdateFn(nint self);

    /// <summary>The list's growth factor (the float the game's code loads), and where it lies.</summary>
    internal readonly record struct Layout(float Grow, nint Constant);

    private static Layout _l;
    private IHook<UpdateFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the fronts' flags", () =>
    {
        var at = Sig.Find(Signatures.FrontFlags);
        _l = Read(at);
        _hook = Patches.Hook<UpdateFn>(at, Update);
    });

    private static void Update(nint self) => Flags(self, _l.Grow);

    /// <summary>
    /// The fronts at +0x88 (0x38 bytes each, their count at +0x94) from the second on: every province word of a front
    /// (at +0, their count at +0x0C) with bit 27 set is given bit 28 when its node's (the table at +0x70, by the word's
    /// low 27 bits) byte at +0x30 is set, and bit 29 when its byte at +0x31 is, both cleared otherwise; the front's
    /// bytes at +0x30 and +0x31 count the provinces with each. A front with a province of the second kind has its
    /// number put on the list at +0x118 (the size at +0x124, the room at +0x120, the allocator at +0x128), which
    /// grows to the larger of one more and <paramref name="grow"/> times its room.
    /// </summary>
    internal static void Flags(nint self, float grow)
    {
        *(int*)(self + 0x124) = 0;
        var fronts = *(int*)(self + 0x94);
        if (fronts <= 1) return;
        var table = (byte*)(*(nint*)(self + 0x70));
        var list = (nint*)(*(nint*)(self + 0x88));
        for (var fi = 1; fi < fronts; fi++)
        {
            var front = (byte*)list + fi * 0x38;
            var data = (uint*)(*(nint*)front);
            byte both = 0, second = 0;
            for (int j = 0, m = *(int*)(front + 0x0C); j < m; j++)
            {
                if (j + 2 < m && (data[j + 2] & 0x08000000u) != 0) Sse.Prefetch0(table + (data[j + 2] & 0x07FFFFFFu) * 0x38L + 0x30);
                var v = data[j];
                if ((v & 0x08000000u) == 0) continue;
                var node = table + (v & 0x07FFFFFFu) * 0x38L;
                if (node[0x30] == 0)
                {
                    data[j] = v & ~0x30000000u;
                    continue;
                }
                data[j] = v | 0x10000000u;
                both++;
                if (node[0x31] == 0) data[j] = (v | 0x10000000u) & ~0x20000000u;
                else
                {
                    data[j] = v | 0x30000000u;
                    second++;
                }
            }
            front[0x30] = both;
            front[0x31] = second;
            if (second == 0) continue;
            var size = *(int*)(self + 0x124);
            var room = *(int*)(self + 0x120);
            if (size != room)
            {
                (*(nint**)(self + 0x118))[size] = fi;
                *(int*)(self + 0x124) = size + 1;
                continue;
            }
            var grown = Math.Max(size + 1, (int)(room * grow));
            var allocator = *(nint*)(self + 0x128);
            var fresh = (nint*)((delegate* unmanaged<nint, nuint, nuint, nint>)(*(nint*)(*(nint*)allocator + 8)))(allocator, (nuint)(uint)grown * 8, 8);
            fresh[size] = fi;
            var old = *(nint**)(self + 0x118);
            for (var i = 0; i < size; i++) fresh[i] = old[i];
            *(int*)(self + 0x124) = 0;
            ((delegate* unmanaged<nint, nint, void>)(*(nint*)(*(nint*)allocator + 0x10)))(allocator, (nint)old);
            *(nint**)(self + 0x118) = fresh;
            *(int*)(self + 0x120) = grown;
            *(int*)(self + 0x124) = size + 1;
        }
    }

    // movss xmm6,[rip+d]: the list's growth factor.
    private static readonly byte[] Grow = [0xF3, 0x0F, 0x10, 0x35];

    /// <summary>The growth factor the update at <paramref name="at"/> loads (within its first 0x100 bytes), and where it lies.</summary>
    internal static Layout Read(nint at)
    {
        var code = new ReadOnlySpan<byte>((void*)at, 0x100);
        for (var i = 0; i + Grow.Length + 4 <= code.Length; i++)
            if (code.Slice(i, Grow.Length).SequenceEqual(Grow))
            {
                var constant = at + i + Grow.Length + 4 + *(int*)(at + i + Grow.Length);
                var grow = *(float*)constant;
                if (!(grow > 0 && grow < 100)) throw new InvalidOperationException("the fronts' list does not grow by a growth factor where expected");
                return new Layout(grow, constant);
            }
        throw new InvalidOperationException("the fronts' flags do not load their list's growth factor where expected");
    }
}
