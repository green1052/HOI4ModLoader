using System.Runtime.Intrinsics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Whether a unit type is one of a list's: the game compares every entry of the list with the type's own id, with
/// its archetype's and with that archetype's parent's one by one, and then asks for the type's categories for every
/// entry. Here the three ids are compared four entries at a time, and the type's categories are asked for once.
/// </summary>
internal sealed unsafe class SubUnitMatch
{
    [Function(CallingConventions.Microsoft)] internal delegate byte MatchFn(nint subUnit, nint list);

    /// <summary>
    /// What the game's code shows the match reads: the unit type's field of its archetype and the archetype's of its
    /// parent (each with the id at +8), and the two functions it asks: a category id's bit, and a unit type's bits.
    /// </summary>
    internal readonly record struct Layout(int Archetype, int Parent, nint IdMask, nint UnitMask);

    private static Layout _l;
    private static delegate* unmanaged<int, ulong> _idMask;
    private static delegate* unmanaged<nint, ulong> _unitMask;
    private IHook<MatchFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the unit types' match", () =>
    {
        var at = Sig.Find(Signatures.SubUnitMatchesList);
        _l = Read(at);
        _idMask = (delegate* unmanaged<int, ulong>)_l.IdMask;
        _unitMask = (delegate* unmanaged<nint, ulong>)_l.UnitMask;
        _hook = Patches.Hook<MatchFn>(at, (subUnit, list) => Matches(subUnit, list, _l.Archetype, _l.Parent, _idMask, _unitMask));
    });

    /// <summary>
    /// Whether the type (its id at +8) of <paramref name="subUnit"/>, the id at +8 of its archetype (at
    /// <paramref name="archetype"/>, a missing one leaves the type's own) and of that archetype's parent (at
    /// <paramref name="parent"/> of the archetype, a missing one leaves the archetype's) is among the list's entries
    /// (at +0, their count at +0x0C); else whether one of their bits (<paramref name="idMask"/>) meets the type's
    /// (<paramref name="unitMask"/>). Nothing asked of a list without entries.
    /// </summary>
    internal static byte Matches(nint subUnit, nint list, int archetype, int parent, delegate* unmanaged<int, ulong> idMask, delegate* unmanaged<nint, ulong> unitMask)
    {
        var n = *(int*)(list + 0x0C);
        if (n <= 0) return 0;
        var data = (int*)(*(nint*)list);
        var own = *(int*)(subUnit + 8);
        var arch = *(nint*)(subUnit + archetype);
        var archId = arch != 0 ? *(int*)(arch + 8) : own;
        var above = arch != 0 ? *(nint*)(arch + parent) : 0;
        var parentId = above != 0 ? *(int*)(above + 8) : archId;
        var a = Vector128.Create(own);
        var b = Vector128.Create(archId);
        var c = Vector128.Create(parentId);
        int i = 0;
        for (; i + 4 <= n; i += 4)
        {
            var v = Vector128.LoadUnsafe(ref data[i]);
            if ((Vector128.Equals(v, a) | Vector128.Equals(v, b) | Vector128.Equals(v, c)).ExtractMostSignificantBits() != 0) return 1;
        }
        for (; i < n; i++)
            if (data[i] == own || data[i] == archId || data[i] == parentId) return 1;
        var wanted = unitMask(subUnit);
        if (wanted == 0) return 0;
        for (var j = 0; j < n; j++)
            if ((idMask(data[j]) & wanted) != 0) return 1;
        return 0;
    }

    // mov rax,[rbp+d]: the unit type's archetype; mov rax,[rax+d]: its parent; mov ecx,[rdi]; call: a category's bit;
    // mov rcx,rbp; mov rbx,rax; call: the type's bits.
    private static readonly byte[] Archetype = [0x48, 0x8B, 0x85], Parent = [0x48, 0x8B, 0x80], CallId = [0x8B, 0x0F, 0xE8], CallUnit = [0x48, 0x8B, 0xCD, 0x48, 0x8B, 0xD8, 0xE8];

    /// <summary>
    /// The two fields and the two functions of the match at <paramref name="at"/> (its first 0x100 bytes): the
    /// archetype's field is the first read off the type through rbp, the parent's the first read off that; the bit of a
    /// category is the first call, the type's bits the second.
    /// </summary>
    internal static Layout Read(nint at)
    {
        var end = at + 0x100;
        var arch = After(at, end, Archetype);
        var parent = After(arch + 4, end, Parent);
        var (idMask, afterId) = Call(at, end, CallId);
        var (unitMask, _) = Call(afterId, end, CallUnit);
        var archetype = *(int*)arch;
        var above = *(int*)parent;
        if (archetype is < 0x400 or > 0x800 || above is < 0x400 or > 0x800) throw new InvalidOperationException("the unit type's archetype and its parent are not read where they were expected");
        return new Layout(archetype, above, idMask, unitMask);
    }

    private static (nint Target, nint After) Call(nint from, nint to, byte[] opcode)
    {
        var at = After(from, to, opcode);
        return (at + 4 + *(int*)at, at + 4);
    }

    /// <summary>Where <paramref name="opcode"/> next is in [<paramref name="from"/>, <paramref name="to"/>): right after it.</summary>
    private static nint After(nint from, nint to, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + opcode.Length <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length;
        throw new InvalidOperationException($"the unit types' match does not contain {Convert.ToHexString(opcode)}");
    }
}
