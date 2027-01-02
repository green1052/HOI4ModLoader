using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The planes of a country's wing groups whose definition has a flag: the game asks each air base for the country's
/// slot and each group for its planes through calls; here the slot is looked up by the tag's index and the group's
/// wings are summed directly.
/// </summary>
internal sealed unsafe class AirWingFlagSum
{
    [Function(CallingConventions.Microsoft)] internal delegate int SumFn(nint country, ulong mask);

    private static JitLayout _game = null!;
    private static int _flags;
    private static delegate* unmanaged<nint, nint> _airData;
    private IHook<SumFn>? _hook;

    /// <summary>Installs the leaf; without the game's layout it stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the air wings' flag sum", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the air wings' flag sum", () =>
        {
            var at = Sig.Find(Signatures.AirWingFlagSum);
            var image = Image.Game;
            var code = (byte*)at;
            var air = code + 0x14 + 5 + *(int*)(code + 0x15);
            if (code[0x14] != 0xE8 || !image.InCode((nint)air, 1)) throw new InvalidOperationException("the air wings' flag sum does not ask the country's air data");
            _airData = (delegate* unmanaged<nint, nint>)air;
            _flags = Flags(code);
            _hook = Patches.Hook<SumFn>(at, (country, mask) => Sum(country, mask, *(nint*)_game.GameState, _game.TagToIndex, _airData, _flags));
        });
    }

    /// <summary>
    /// The definition's flags field: the displacement (from +0x400 to +0x800) of the test [rax+disp32],rbp among the
    /// function's first 0x120 bytes (its .pdata entry ends earlier). Throws when there is none.
    /// </summary>
    internal static int Flags(byte* code)
    {
        for (var i = 0; i + 14 <= 0x120; i++)
            if (code[i] == 0x48 && code[i + 1] == 0x8B && code[i + 2] == 0x0B && code[i + 3] == 0x48 && code[i + 4] == 0x8B && code[i + 5] == 0x41 && code[i + 6] == 0x20 && code[i + 7] == 0x48 && code[i + 8] == 0x85 && code[i + 9] == 0xA8)
            {
                var displacement = *(int*)(code + i + 10);
                if (displacement is >= 0x400 and <= 0x800) return displacement;
            }
        throw new InvalidOperationException("the air wings' flag sum does not test its wings' definitions");
    }

    /// <summary>
    /// The planes of the groups whose definition (at +0x20) has the int64 at <paramref name="flags"/> meeting the
    /// mask: over the bases of the country's air data (at +0x10, the count at +0x1C) that have the country's slot
    /// (the tag at +8, its index against the count at +0x3C, the slot in the array at +0x30), the groups at +0xB8 of
    /// the slot (the count at +0xC), each group's planes being its wings' (at +0x28, the count at +0x34) counts at
    /// +0x7C summed.
    /// </summary>
    internal static int Sum(nint country, ulong mask, nint gameState, int tagToIndex, delegate* unmanaged<nint, nint> airData, int flags)
    {
        var air = airData(country);
        var bases = (byte**)(*(nint*)(air + 0x10));
        var end = bases + *(int*)(air + 0x1C);
        if (bases == end) return 0;
        var index = LeafBypass.Index(gameState, tagToIndex, country + 8);
        var total = 0;
        for (var b = bases; b != end; b++)
        {
            var airBase = *b;
            if (index >= (uint)*(int*)(airBase + 0x3C)) continue;
            var slot = *(nint*)(*(nint*)(airBase + 0x30) + 8L * index);
            if (slot == 0) continue;
            var groups = (byte**)(*(nint*)(slot + 0xB8));
            for (var g = groups; g != groups + *(int*)(slot + 0xB8 + 0xC); g++)
            {
                var group = *g;
                if ((*(ulong*)(*(nint*)(group + 0x20) + flags) & mask) == 0) continue;
                var wings = (nint*)(*(nint*)(group + 0x28));
                for (var w = 0; w < *(int*)(group + 0x34); w++) total += *(int*)(wings[w] + 0x7C);
            }
        }
        return total;
    }
}
