using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A scripted diplomatic action's three questions, answered at once where the game would answer them the same after
/// building its scopes: whether its first list (the definition's count at +0x4C) is empty, whether its second (+0xFC)
/// is, and whether it costs nothing and needs nothing: both its cost and its political power are constants that are
/// not above 0 (a scripted value's byte at +9 says constant and its +0x40 holds it) and its list at +0xA4 is empty.
/// Each is a virtual slot of the action; otherwise the game's own function runs.
/// </summary>
internal sealed unsafe class ScriptedDiplo
{
    [Function(CallingConventions.Microsoft)] internal delegate byte OneFn(nint action);
    [Function(CallingConventions.Microsoft)] internal delegate byte FourFn(nint action, nint tooltip, nint a3, nint a4);

    /// <summary>The definition (the pointer at +0x78 of the action): the three counts, the two scripted values, and a scripted value's constant flag and value.</summary>
    internal const int Definition = 0x78, First = 0x4C, Second = 0xFC, Third = 0xA4, Cost = 0x320, Power = 0x3F0, Fixed = 9, Value = 0x40;

    private IHook<OneFn>? _first, _third;
    private IHook<FourFn>? _second;

    internal void Install(Logger log) => Part.Try(log, "the scripted diplomacy's empty answers", () =>
    {
        var (available, shown, affordable) = Read(Image.Game, Sig.VTable(Signatures.ScriptedDiploAction));
        IHook<OneFn>? first = null, third = null;
        IHook<FourFn>? second = null;
        first = Patches.Hook<OneFn>(available, action => Empty(action, First) ? (byte)1 : first!.OriginalFunction(action));
        second = Patches.Hook<FourFn>(shown, (action, tooltip, a3, a4) => Empty(action, Second) ? (byte)1 : second!.OriginalFunction(action, tooltip, a3, a4));
        third = Patches.Hook<OneFn>(affordable, action => Free(action) ? (byte)1 : third!.OriginalFunction(action));
        (_first, _second, _third) = (first, second, third);
    });

    /// <summary>Whether the action's definition has nothing at its <paramref name="count"/>: the game then answers 1 after building its scopes.</summary>
    internal static bool Empty(nint action, int count) => *(int*)(*(nint*)(action + Definition) + count) == 0;

    /// <summary>Whether the action costs nothing and needs nothing: the cost and the political power constants not above 0, and nothing in the third list.</summary>
    internal static bool Free(nint action)
    {
        var definition = (byte*)(*(nint*)(action + Definition));
        return *(int*)(definition + Third) == 0 && Constant(definition + Cost) && Constant(definition + Power);
    }

    /// <summary>Whether a scripted value is a constant that is not above 0: what its evaluation answers at once.</summary>
    private static bool Constant(byte* value) => value[Fixed] != 0 && *(long*)(value + Value) <= 0;

    /// <summary>
    /// The three slots of the action's vtable (34, 39 and 60), each checked where it reads what the shortcut reads:
    /// the definition's pointer, its count, the two scripted values' places, and the evaluation's constant path.
    /// </summary>
    internal static (nint Available, nint Shown, nint Affordable) Read(Image image, nint vtable)
    {
        var available = image.Pointer(vtable + 8 * 34);
        var shown = image.Pointer(vtable + 8 * 39);
        var affordable = image.Pointer(vtable + 8 * 60);
        Expect(available + 0x57, [0x48, 0x8B, 0x4B, 0x78, 0x83, 0x79, 0x4C, 0x00, 0x74]);          // mov rcx,[rbx+78h]; cmp dword [rcx+4Ch],0; je
        Expect(shown + 0x72, [0x48, 0x8B, 0x43, 0x78, 0x44, 0x39, 0xB0, 0xFC, 0, 0, 0, 0x0F, 0x84]);  // mov rax,[rbx+78h]; cmp [rax+0FCh],r14d; je
        Expect(affordable + 0x57, [0x48, 0x8B, 0x5B, 0x78, 0x48, 0x8D, 0x8B, 0x20, 3, 0, 0]);        // mov rbx,[rbx+78h]; lea rcx,[rbx+320h]
        Expect(affordable + 0xAE, [0x48, 0x8D, 0x8B, 0xF0, 3, 0, 0]);                                 // lea rcx,[rbx+3F0h]
        Expect(affordable + 0xF9, [0x83, 0xBB, 0xA4, 0, 0, 0, 0, 0x74]);                               // cmp dword [rbx+0A4h],0; je
        if (*(byte*)(affordable + 0x77) != 0xE8) throw new InvalidOperationException("the scripted diplomacy's third question does not evaluate its cost where expected");
        var evaluate = affordable + 0x77 + 5 + *(int*)(affordable + 0x77 + 1);
        Expect(evaluate + 0x33, [0x44, 0x38, 0x71, 9, 0x74, 0x0C, 0x48, 0x8B, 0x41, 0x40, 0x48, 0x89, 0x02, 0xE9]); // cmp [rcx+9],r14b; je; mov rax,[rcx+40h]
        return (available, shown, affordable);
    }

    private static void Expect(nint at, byte[] opcode)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode)) throw new InvalidOperationException($"a scripted diplomatic action's question is not shaped as expected at 0x{at:X}");
    }
}
