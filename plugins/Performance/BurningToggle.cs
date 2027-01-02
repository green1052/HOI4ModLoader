using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Whether a map object's burning is on: every item of it is switched on, and its flag byte takes bits 2 and 3;
/// switched off, the items are cleared when bit 2 is set or bit 3 is not, and the flag byte loses bit 2 and takes
/// bit 3. The game asks a function to clear each item; here the clearing (its count at +0xC set to 0, and its mesh
/// put into the state "idle" by one animation function and reset by the other) is done where the game's loop is,
/// as the reference has it.
/// </summary>
internal sealed unsafe class BurningToggle
{
    [Function(CallingConventions.Microsoft)] internal delegate void ToggleFn(nint self, byte enable);

    /// <summary>The item's switching on, the name of the mesh's idle state, the animation function told the state, and the one that resets it.</summary>
    internal readonly record struct Layout(nint SetOn, nint Idle, nint Animate, nint Reset);

    private static Layout _l;
    private static delegate* unmanaged<nint, void> _setOn;
    private static delegate* unmanaged<nint, byte*, uint, void> _animate;
    private static delegate* unmanaged<nint, uint, void> _reset;
    private IHook<ToggleFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the burning's toggle", () =>
    {
        var at = Sig.Find(Signatures.BurningToggle);
        _l = Read(at);
        _setOn = (delegate* unmanaged<nint, void>)_l.SetOn;
        _animate = (delegate* unmanaged<nint, byte*, uint, void>)_l.Animate;
        _reset = (delegate* unmanaged<nint, uint, void>)_l.Reset;
        _hook = Patches.Hook<ToggleFn>(at, (self, enable) => Toggle((byte*)self, enable, _l.Idle, _setOn, _animate, _reset));
    });

    /// <summary>
    /// The burning of the object at <paramref name="self"/>: on, every item (the pointers at +0x1530, their count at
    /// +0x153C) is switched on by <paramref name="setOn"/> and the flag byte at +0x1761 takes 0x0C; off, the items
    /// are cleared (<see cref="Clear"/>) while the flag byte has bit 2 or lacks bit 3, and the byte as it is then
    /// loses bit 2 and takes bit 3.
    /// </summary>
    internal static void Toggle(byte* self, byte enable, nint idle, delegate* unmanaged<nint, void> setOn, delegate* unmanaged<nint, byte*, uint, void> animate, delegate* unmanaged<nint, uint, void> reset)
    {
        var items = (nint*)(*(nint*)(self + 0x1530));
        var end = items + *(int*)(self + 0x153C);
        var flags = self + 0x1761;
        if (enable != 0)
        {
            for (; items != end; items++) setOn(*items);
            *flags |= 0x0C;
            return;
        }
        if ((*flags & 4) != 0 || (*flags & 8) == 0)
            for (; items != end; items++) Clear((byte*)*items, idle, animate, reset);
        *flags = (byte)((*flags & 0xFB) | 8);
    }

    /// <summary>An item's clearing: its count at +0xC is set to 0, and a mesh it has (the pointer at +0) is put into the state <paramref name="idle"/> by <paramref name="animate"/> and then reset by <paramref name="reset"/>.</summary>
    internal static void Clear(byte* item, nint idle, delegate* unmanaged<nint, byte*, uint, void> animate, delegate* unmanaged<nint, uint, void> reset)
    {
        *(int*)(item + 0x0C) = 0;
        var mesh = *(nint*)item;
        if (mesh == 0) return;
        animate(mesh, (byte*)idle, 0);
        reset(*(nint*)item, 0);
    }

    /// <summary>
    /// What the toggle at <paramref name="at"/> asks: its first call (0x33: the switching on) and its second (0x7B:
    /// the clearing), and in the clearing the state's name (lea rdx,[rip+], 0x1B), the animation function (0x22) and
    /// the reset (the jmp at 0x31).
    /// </summary>
    internal static Layout Read(nint at)
    {
        ReadOnlySpan<byte> code = new((void*)at, 0x80);
        if (code[0x33] != 0xE8 || code[0x7B] != 0xE8) throw new InvalidOperationException("the burning's toggle does not call where expected");
        var setOn = Target(at + 0x33);
        var clear = Target(at + 0x7B);
        ReadOnlySpan<byte> clearing = new((void*)clear, 0x3C);
        // mov dword [rcx+0Ch],0; mov rcx,[rcx]; test rcx,rcx; je ...; xor r8d,r8d; lea rdx,[rip+]; call; mov rcx,[rbx]; xor edx,edx; ...; jmp
        ReadOnlySpan<byte> head = [0x40, 0x53, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x8B, 0xD9, 0xC7, 0x41, 0x0C, 0, 0, 0, 0, 0x48, 0x8B, 0x09, 0x48, 0x85, 0xC9, 0x74, 0x1E, 0x45, 0x33, 0xC0, 0x48, 0x8D, 0x15];
        if (!clearing[..head.Length].SequenceEqual(head) || clearing[0x22] != 0xE8 || !clearing.Slice(0x27, 11).SequenceEqual(new byte[] { 0x48, 0x8B, 0x0B, 0x33, 0xD2, 0x48, 0x83, 0xC4, 0x20, 0x5B, 0xE9 }))
            throw new InvalidOperationException("the burning's clearing is not shaped as expected");
        var idle = clear + 0x1B + 7 + *(int*)(clear + 0x1B + 3);
        return new Layout(setOn, idle, Target(clear + 0x22), clear + 0x31 + 5 + *(int*)(clear + 0x31 + 1));
    }

    /// <summary>Where the <c>call rel32</c> at <paramref name="call"/> goes.</summary>
    private static nint Target(nint call) => call + 5 + *(int*)(call + 1);
}
