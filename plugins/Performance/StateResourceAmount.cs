using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// How much of a resource a state produces, and how much of it a holder may export. The game asks the state's own
/// modifier for its values through calls and, with a tooltip, builds a text around them. Here each value is read
/// through the shadow when it is installed, else through the game's CModifier::GetValue, and the sums are done at
/// once; a tooltip is left to the game.
/// </summary>
internal sealed unsafe class StateResourceAmount
{
    [Function(CallingConventions.Microsoft)] internal delegate nint AmountFn(nint state, nint result, nint resource, nint tooltip);
    [Function(CallingConventions.Microsoft)] internal delegate nint ExportFn(nint holder, nint result, nint resource, long ratio, long factor, long scale);

    private static JitLayout _game = null!;
    private static StateResourceOutput.World _world = null!;
    private static uint _localFactor;
    private IHook<AmountFn>? _amount;
    private IHook<ExportFn>? _export;

    /// <summary>Installs the two leaves, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the state's resource amount", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the state's resource amount", () =>
        {
            _world = StateResourceOutput.Resolve(_game);
            var at = Sig.Find(Signatures.StateResourceAmount);
            _localFactor = LocalFactor((byte*)at, (int)(Sig.Function(at).End - at), _world.GetValue);
            IHook<AmountFn>? hook = null;
            hook = Patches.Hook<AmountFn>(at, (state, result, resource, tooltip) =>
            {
                if (tooltip != 0) return hook!.OriginalFunction(state, result, resource, tooltip);
                *(long*)result = Amount(state, resource, _localFactor, _world);
                return result;
            });
            _amount = hook;
        });
        Part.Try(log, "the state's resource export", () =>
        {
            _world ??= StateResourceOutput.Resolve(_game);
            _export = Patches.Hook<ExportFn>(Sig.Find(Signatures.StateResourceExport), (holder, result, resource, ratio, factor, scale) =>
            {
                *(long*)result = Export(holder, resource, ratio, factor, scale, *(nint*)_game.GameState, _game.TagToIndex, _world);
                return result;
            });
        });
    }

    /// <summary>
    /// The id of the modifier a resource's local factor is asked for: the immediate of the mov r8d (41 B8 .. 00 00)
    /// from +0x200 on in the function's first <paramref name="within"/> bytes, that a call to CModifier::GetValue
    /// follows within 20 bytes. Throws when there is none.
    /// </summary>
    internal static uint LocalFactor(byte* code, int within, delegate* unmanaged<nint, nint, uint, nint> getValue)
    {
        for (var i = 0x200; i + 26 <= within; i++)
            if (code[i] == 0x41 && code[i + 1] == 0xB8 && code[i + 4] == 0 && code[i + 5] == 0)
                for (var k = 6; k <= 20; k++)
                    if (code[i + k] == 0xE8 && (nint)(code + i + k + 5) + *(int*)(code + i + k + 1) == (nint)getValue)
                        return *(uint*)(code + i + 2);
        throw new InvalidOperationException("the resource's local factor is not named before its value is asked");
    }

    /// <summary>
    /// How much of the resource the state produces: the definition's base in the state's list, the state's own
    /// modifier's value for the definition's id at +0xF0 while the byte at +0x1B4 is set, and the first long of the
    /// resource's 16-byte entry (by its id at +0xD8) in the array at +0x1C0, summed; the sum times the modifier's
    /// value for the id at +0xF4 and for <paramref name="localFactor"/>, each with 100000 added and never below 0,
    /// over 100000 each time.
    /// </summary>
    internal static long Amount(nint state, nint resource, uint localFactor, StateResourceOutput.World world)
    {
        var modifier = state + 0x558;
        var getValue = world.GetValue;
        var add = *(byte*)(state + 0x1B4) != 0 ? StateResourceOutput.Value(modifier, *(uint*)(resource + 0xF0), getValue) : 0L;
        var extra = *(long*)(*(nint*)(state + 0x1C0) + 16L * *(int*)(resource + 0xD8));
        long first = unchecked(StateResourceOutput.Value(modifier, *(uint*)(resource + 0xF4), getValue) + 100000L), second = unchecked(StateResourceOutput.Value(modifier, localFactor, getValue) + 100000L);
        if (first <= 0) first = 0;
        if (second <= 0) second = 0;
        var scaled = unchecked(unchecked(extra + add + StateValues.Base(state, resource)) * first) / 100000L;
        return unchecked(scaled * second) / 100000L;
    }

    /// <summary>
    /// How much of the resource the holder may export: nothing when the holder's controller does not match the
    /// resource, or without the state at +0x80, the array at +0x90 (the count at +0x9C) or an entry for the resource's
    /// id in it. Else the output (<see cref="StateResourceOutput.Calc"/> for the small slot) less the entry's factor
    /// times <paramref name="factor"/> and <paramref name="ratio"/> over 100000 each, plus the state's extra: its own
    /// modifier's value for the definition's id at +0xF8 while its int at +0x8BC or its byte at +0x1B5 is set. Of that
    /// the positive part times the holder's long at +0x348 over 100000, less the modifier's value for the id at +0xFC.
    /// </summary>
    internal static long Export(nint holder, nint resource, long ratio, long factor, long scale, nint gameState, int tagToIndex, StateResourceOutput.World world)
    {
        if (holder == 0 || resource == 0 || ControllerMatch.Matches(holder, resource, gameState, tagToIndex) == 0) return 0;
        var state = *(nint*)(holder + 0x80);
        var id = *(int*)(resource + 0xD8);
        var entries = (long*)(*(nint*)(holder + 0x90));
        if (state == 0 || entries == null || id < 0 || id >= *(int*)(holder + 0x9C)) return 0;
        var modifier = state + 0x558;
        var getValue = world.GetValue;
        var extra = *(int*)(state + 0x8BC) != 0 || *(byte*)(state + 0x1B5) != 0 ? StateResourceOutput.Value(modifier, *(uint*)(resource + 0xF8), getValue) : 0L;
        var output = StateResourceOutput.Calc(holder, id, ratio, scale, 1, world);
        var taken = unchecked(unchecked(entries[2L * id] * factor) / 100000L * ratio) / 100000L;
        var net = output - taken + extra;
        return unchecked((net > 0 ? net : 0) * *(long*)(holder + 0x348)) / 100000L - StateResourceOutput.Value(modifier, *(uint*)(resource + 0xFC), getValue);
    }
}
