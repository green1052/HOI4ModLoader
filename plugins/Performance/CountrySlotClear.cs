using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A country slot's clear (the slots at +0x30, by the tag's index; the tag 0 is the index 0) zeroes the 8 bytes at
/// +0xF0 of the slot when there is one. Here the tag's index is read from the game state's tag table directly, as the
/// game's own lookup does, instead of through its call.
/// </summary>
internal sealed unsafe class CountrySlotClear
{
    [Function(CallingConventions.Microsoft)] internal delegate void ClearFn(nint self, nint tag);

    private const int Slots = 0x30, Cleared = 0xF0;
    private static JitLayout _game = null!;
    private IHook<ClearFn>? _clear;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the country slots", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the country slot's clear", () => _clear = Patches.Hook<ClearFn>(Sig.Find(Signatures.CountrySlotClear), Clear));
    }

    private void Clear(nint self, nint tag)
    {
        var raw = *(uint*)tag;
        var index = raw == 0 ? 0 : *(int*)(*(nint*)(*(nint*)_game.GameState + _game.TagToIndex) + 4L * raw);
        Zero((byte*)self, index);
    }

    /// <summary>Zeroes the 8 bytes at +0xF0 of the slot at <paramref name="index"/> when there is one.</summary>
    internal static void Zero(byte* self, int index)
    {
        var slot = ((byte**)(*(nint*)(self + Slots)))[index];
        if (slot != null) *(ulong*)(slot + Cleared) = 0;
    }
}
