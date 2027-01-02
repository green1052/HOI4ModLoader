using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Whether a unit has new entities to draw around it: the units of its adjacent provinces are gone through, and
/// each that is not fighting and not marked yet is asked its relation to the unit's country, then a flag, and is
/// then marked with that country's index. The game asks a leaf for the country's index twice for every such unit;
/// here the index is looked up once, as the reference has it. Everything else goes through the game's own functions.
/// </summary>
internal sealed unsafe class EntityDirtyCheck
{
    [Function(CallingConventions.Microsoft)] internal delegate void CheckFn(nint unit);

    /// <summary>The three functions the check asks: the relation of a unit to a tag pair, a unit's flag, and the marking of a unit with an index.</summary>
    internal readonly record struct Layout(nint Relation, nint Flag, nint Mark);

    private static Layout _l;
    private static JitLayout _game = null!;
    private static delegate* unmanaged<nint, uint*, int> _relation;
    private static delegate* unmanaged<nint, byte> _flag;
    private static delegate* unmanaged<nint, int, byte, int, void> _mark;
    private IHook<CheckFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the entities' dirty check", () =>
    {
        var at = Sig.Find(Signatures.EntityDirtyCheck);
        _game = TriggerJit.Game ?? JitLayout.Resolve();
        _l = Read(at, _game.GameState, Sig.Find(Signatures.LeafTagIndex));
        _relation = (delegate* unmanaged<nint, uint*, int>)_l.Relation;
        _flag = (delegate* unmanaged<nint, byte>)_l.Flag;
        _mark = (delegate* unmanaged<nint, int, byte, int, void>)_l.Mark;
        _hook = Patches.Hook<CheckFn>(at, Check);
    });

    private static void Check(nint unit)
    {
        if (*(long*)(unit + 0x2F8) != 0) return;
        var sub = (byte*)(*(nint*)(unit + 0x1F0));
        var flags = (byte*)(*(nint*)(sub + 0xB8));
        if ((flags[0xD2] & 8) == 0) return;
        // The game state's provinces: the virtual call the game makes at +0x12C (slot 2 of the object at +8 of the game state).
        var state = *(byte**)_game.GameState;
        var provinces = (byte**)(((delegate* unmanaged<nint, nint>)(*(nint**)(state + 8))[2])((nint)(state + 8)));
        var adj = (byte*)(*(nint*)(flags + 0x70));
        var end = adj + (long)*(int*)(flags + 0x7C) * 0x30;
        if (adj == end) return;
        var raw = *(uint*)(unit + 0x1D8);
        var index = raw != 0 ? (*(uint**)(state + _game.TagToIndex))[raw] : 0u;
        uint* pair = stackalloc uint[2];
        pair[0] = raw;
        pair[1] = index;
        Sweep(adj, end, provinces, pair, index, _relation, _flag, _mark);
    }

    /// <summary>
    /// The units of the provinces (the table of <paramref name="provinces"/>, by the id at +8 of each adjacency
    /// entry of 0x30 bytes in [<paramref name="adj"/>, <paramref name="end"/>); a province's units at +0xF8, their
    /// count at +0x104) that are not fighting (+0x20C not above 0) and not marked (+0x374), whose relation to the
    /// unit's tag <paramref name="pair"/> (its raw tag and the index) is not above 1 and whose flag is 0, are marked
    /// with the <paramref name="index"/> and 1, as the game's three functions have it.
    /// </summary>
    internal static void Sweep(byte* adj, byte* end, byte** provinces, uint* pair, uint index,
        delegate* unmanaged<nint, uint*, int> relation, delegate* unmanaged<nint, byte> flag, delegate* unmanaged<nint, int, byte, int, void> mark)
    {
        for (; adj != end; adj += 0x30)
        {
            var province = (byte*)(provinces[*(int*)(adj + 8)]);
            var units = (nint*)(*(nint*)(province + 0xF8));
            var last = units + *(int*)(province + 0x104);
            for (; units != last; units++)
            {
                var other = *units;
                if (*(int*)(other + 0x20C) > 0 || *(int*)(other + 0x374) != 0) continue;
                if (relation(other, pair) > 1 || flag(other) != 0) continue;
                mark(other, (int)index, 1, 0);
            }
        }
    }

    /// <summary>
    /// What the check at <paramref name="at"/> asks: its calls at 0x1EC, 0x1F9 and 0x227 (the relation, the flag and
    /// the marking), with its two calls of the tag's index leaf (0x1DB and 0x217, to <paramref name="tagIndex"/>)
    /// and its read of the game state's slot at 0x12C (<paramref name="gameState"/>) where expected.
    /// </summary>
    internal static Layout Read(nint at, nint gameState, nint tagIndex)
    {
        foreach (var call in new[] { 0x1DB, 0x1EC, 0x1F9, 0x217, 0x227 })
            if (*(byte*)(at + call) != 0xE8) throw new InvalidOperationException("the entities' dirty check does not call where expected");
        if (Target(at + 0x1DB) != tagIndex || Target(at + 0x217) != tagIndex) throw new InvalidOperationException("the entities' dirty check does not ask for the tag's index where expected");
        ReadOnlySpan<byte> load = [0x48, 0x8B, 0x0D];
        if (!new ReadOnlySpan<byte>((void*)(at + 0x12C), 3).SequenceEqual(load) || at + 0x12C + 7 + *(int*)(at + 0x12F) != gameState)
            throw new InvalidOperationException("the entities' dirty check does not read the game state where expected");
        return new Layout(Target(at + 0x1EC), Target(at + 0x1F9), Target(at + 0x227));
    }

    /// <summary>Where the <c>call rel32</c> at <paramref name="call"/> goes.</summary>
    private static nint Target(nint call) => call + 5 + *(int*)(call + 1);
}
