using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A unit's strength cap: the unit's strength handle (two words at +0x740) is resolved through the game's handle
/// tables to the country it names, and the cap is the unit's own cap (+0x308, at least 100) times that country's
/// strength ratio over 100000, kept between 0 and that cap. The game asks one function to resolve the handle and,
/// inside it, another for the table's entry; here the entry is found without those two calls. The ratio is still
/// asked for.
/// </summary>
internal sealed unsafe class UnitStrCap
{
    [Function(CallingConventions.Microsoft)] internal delegate void CapFn(nint unit);

    /// <summary>
    /// The handle managers' three slots (the high one's, the middle one's and the low ones' array), the tables' hash
    /// multiplier and the strength ratio function.
    /// </summary>
    internal readonly record struct Layout(nint High, nint Middle, nint Low, ulong Hash, nint Ratio);

    private static Layout _l;
    private static delegate* unmanaged<nint, long*, nint> _ratio;
    private IHook<CapFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "a unit's strength cap", () =>
    {
        var at = Sig.Find(Signatures.UnitStrCap);
        _l = Read(at);
        _ratio = (delegate* unmanaged<nint, long*, nint>)_l.Ratio;
        _hook = Patches.Hook<CapFn>(at, Cap);
    });

    private static void Cap(nint unit)
    {
        var handle = (uint*)(unit + 0x740);
        if (handle[0] == 0 && handle[1] == 0) return;
        var country = Resolve(handle, _l.High, _l.Middle, _l.Low, _l.Hash);
        if (country == 0) return;
        long ratio = 0;
        _ratio(country, &ratio);
        *(long*)(unit + 0x700) = Capped(*(long*)(unit + 0x308), ratio);
    }

    /// <summary>
    /// The object of the handle (its two words), or 0: through the manager its high word names (above 0x1268 the one
    /// in <paramref name="high"/>, under 0x64 the <paramref name="low"/> array's entry, else the one in
    /// <paramref name="middle"/>), whose table (at +8, its mask at +0x14) has 24-byte entries: the one at the index
    /// of the key's hash (<paramref name="hash"/> times its two words as one) is the first, and the walk goes on
    /// while the entry's probe byte at +4 is not below the distance; the entry whose words at +8 are the handle's
    /// holds the object at +0x10.
    /// </summary>
    internal static nint Resolve(uint* handle, nint high, nint middle, nint low, ulong hash)
    {
        var first = handle[0];
        var manager = first > 0x1268 ? *(nint*)high : first < 0x64 ? *(nint*)(low + first * 8) : *(nint*)middle;
        if (manager == 0) return 0;
        var buckets = (byte*)(*(nint*)(manager + 8));
        var mask = *(int*)(manager + 0x14);
        var product = (((ulong)first << 32) + handle[1]) * hash;
        var entry = buckets + (((uint)(product >> 32) ^ (uint)product) & (uint)mask) * 24L;
        for (byte distance = 1; distance <= entry[4]; distance++, entry += 24)
            if (*(uint*)(entry + 0x0C) == handle[1] && *(uint*)(entry + 8) == first) return *(nint*)(entry + 0x10);
        return 0;
    }

    /// <summary>
    /// The cap: the unit's own cap or 100, whichever is greater, times the ratio over 100000 (the product as 64 bits
    /// wrap it, the share cut toward zero), kept at 0 at least and at that one at most.
    /// </summary>
    internal static long Capped(long own, long ratio)
    {
        var basis = own > 100 ? own : 100;
        var value = unchecked(basis * ratio) / 100000;
        return value < 0 ? 0 : value > basis ? basis : value;
    }

    // mov r8,[rcx+150h]; mov r9,rdx: the strength ratio's beginning; imul rdx,rax,imm32: the tables' hash.
    private static readonly byte[] RatioStart = [0x4C, 0x8B, 0x81, 0x50, 0x01, 0x00, 0x00, 0x4C, 0x8B, 0xCA], HashAt = [0x48, 0x69, 0xD0];

    /// <summary>
    /// What the cap at <paramref name="at"/> reads: its two calls (0x1B: the handle's resolution, 0x2D: the strength
    /// ratio), the resolution's three rip-relative loads (0x0D: mov rax,[rip+], 0x36: lea r8,[rip+], 0x4E: mov
    /// rax,[rip+]) and, from the table's lookup the resolution calls first, the hash's multiplier.
    /// </summary>
    internal static Layout Read(nint at)
    {
        var resolveCall = at + 0x1B;
        var ratioCall = at + 0x2D;
        if (*(byte*)resolveCall != 0xE8 || *(byte*)ratioCall != 0xE8) throw new InvalidOperationException("a unit's strength cap does not ask for its handle and the ratio where expected");
        var ratio = ratioCall + 5 + *(int*)(ratioCall + 1);
        Expect(ratio, RatioStart, "the strength ratio does not read its maximum where expected");
        var resolve = resolveCall + 5 + *(int*)(resolveCall + 1);
        // sub rsp,28h; mov eax,[rcx]; cmp eax,1268h ... cmp eax,64h: the ranges of the high word.
        Expect(resolve, [0x48, 0x83, 0xEC, 0x28, 0x8B, 0x01, 0x3D, 0x68, 0x12, 0x00, 0x00], "the handle's resolution does not split its handles where expected");
        Expect(resolve + 0x31, [0x83, 0xF8, 0x64], "the handle's resolution does not split its handles where expected");
        var high = Global(resolve + 0x0D, [0x48, 0x8B, 0x05]);
        var low = Global(resolve + 0x36, [0x4C, 0x8D, 0x05]);
        var middle = Global(resolve + 0x4E, [0x48, 0x8B, 0x05]);
        var lookupCall = resolve + 0x1F;
        if (*(byte*)lookupCall != 0xE8) throw new InvalidOperationException("the handle's resolution does not call its lookup where expected");
        var lookup = lookupCall + 5 + *(int*)(lookupCall + 1);
        ReadOnlySpan<byte> code = new((void*)lookup, 0x40);
        for (var i = 0; i + HashAt.Length + 4 <= code.Length; i++)
            if (code.Slice(i, HashAt.Length).SequenceEqual(HashAt)) return new Layout(high, middle, low, (ulong)(long)*(int*)(lookup + i + HashAt.Length), ratio);
        throw new InvalidOperationException("the handle tables' lookup does not hash with a multiplier where expected");
    }

    /// <summary>The global a rip-relative instruction at <paramref name="at"/> names, once its opcode is <paramref name="opcode"/>.</summary>
    private static nint Global(nint at, byte[] opcode)
    {
        Expect(at, opcode, "the handle's resolution does not read its managers where expected");
        return at + 7 + *(int*)(at + 3);
    }

    private static void Expect(nint at, byte[] opcode, string what)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode)) throw new InvalidOperationException(what);
    }
}
