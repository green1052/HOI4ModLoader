using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A state's output of a resource: the game reads two arrays of the state and its value at +0x3D8 through a call to
/// the game static, and for fuel asks the owner's country for a modifier's value. Here the arrays are read directly,
/// the game static through its slot, and the modifier through the shadow when it is installed.
/// </summary>
internal sealed unsafe class StateResourceOutput
{
    [Function(CallingConventions.Microsoft)] internal delegate nint OutputFn(nint state, nint result, int resource, long ratio, long scale, byte useSmall);

    /// <summary>
    /// How the output is worked out: the slot of the game state (its tag table and country array inside), the slot of
    /// the game static, the modifier within a country, and the game's CModifier::GetValue.
    /// </summary>
    internal sealed class World(nint gameState, int tagToIndex, int countries, byte* gameStatic, int modifierOfCountry, delegate* unmanaged<nint, nint, uint, nint> getValue)
    {
        internal readonly nint GameState = gameState;
        internal readonly int TagToIndex = tagToIndex, Countries = countries;
        internal readonly byte* GameStatic = gameStatic;
        internal readonly int ModifierOfCountry = modifierOfCountry;
        internal readonly delegate* unmanaged<nint, nint, uint, nint> GetValue = getValue;
    }

    private static JitLayout _game = null!;
    private static World _world = null!;
    private IHook<OutputFn>? _hook;

    /// <summary>Installs the leaf; without the game's layout it stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the state's resource output", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the state's resource output", () =>
        {
            _world = Resolve(_game);
            _hook = Patches.Hook<OutputFn>(Sig.Find(Signatures.StateResourceOutput), (state, result, resource, ratio, scale, useSmall) =>
            {
                *(long*)result = Calc(state, resource, ratio, scale, useSmall, _world);
                return result;
            });
        });
    }

    /// <summary>
    /// What the output is worked out from, read from the game's code: the game's layout, the game static's slot, the
    /// modifier within a country and CModifier::GetValue.
    /// </summary>
    internal static World Resolve(JitLayout game)
    {
        var at = Sig.Find(Signatures.StateResourceOutput);
        var whole = (int)(Sig.Function(at).End - at);
        var code = (byte*)at;
        var getValue = Sig.Find(Signatures.ModifierGetValue);
        var call = StateValues.Called(code, whole, getValue);
        // lea rcx,[rax+the modifier]: the owner's country is named with its modifier right before the call.
        if (call[-7] != 0x48 || call[-6] != 0x8D || call[-5] != 0x88) throw new InvalidOperationException("the owner's modifier is not named before its value is asked");
        return new World(game.GameState, game.TagToIndex, game.Countries, StaticSlot(Image.Game, code, whole), *(int*)(call - 4), (delegate* unmanaged<nint, nint, uint, nint>)getValue);
    }

    /// <summary>
    /// The slot of the game static: the function's call that is followed by mov rcx,[rax+60h]; cmp ebp,[rcx+0D8h]
    /// goes to a getter whose first mov rax,[rip+disp32] names it. Throws when either is not there.
    /// </summary>
    internal static byte* StaticSlot(Image image, byte* at, int within)
    {
        for (var i = 0; i + 15 <= within; i++)
            if (at[i] == 0xE8 && at[i + 5] == 0x48 && at[i + 6] == 0x8B && at[i + 7] == 0x48 && at[i + 8] == 0x60 && at[i + 9] == 0x3B && at[i + 10] == 0xA9 && *(int*)(at + i + 11) == 0xD8)
            {
                var getter = at + i + 5 + *(int*)(at + i + 1);
                for (var j = 0; j + 7 <= 0x1C; j++)
                    if (getter[j] == 0x48 && getter[j + 1] == 0x8B && getter[j + 2] == 0x05 && image.InData((nint)(getter + j + 7 + *(int*)(getter + j + 3)), 8))
                        return getter + j + 7 + *(int*)(getter + j + 3);
                throw new InvalidOperationException("the game static's getter does not read a slot");
            }
        throw new InvalidOperationException("the game static is not asked before the fuel's id is compared");
    }

    /// <summary>
    /// The output of the resource: its base in the array at +0x2A0 (the count at +0x2AC, two longs per resource) with
    /// its factor in the array at +0x90 (the count at +0x9C) or +0x140 (at +0x14C) by twice the id; the factor times
    /// the scale over 100000, times the state's value at +0x3D8 over 100000, is added to the base, and the sum times
    /// the ratio over 100000. Without the state, a negative id or one past either count it is 0. For the game static's
    /// fuel resource (the int at +0xD8 of the object at +0x60) the base is scaled by the owner's modifier (the tag at
    /// +0x80, its country's modifier, id 0xDD) over 100000 added to 1 first; without an owner or a country it is 0.
    /// </summary>
    internal static long Calc(nint state, int resource, long ratio, long scale, byte useSmall, World world)
    {
        if (state == 0 || resource < 0) return 0;
        var small = useSmall != 0;
        var bases = (long*)(*(nint*)(state + 0x2A0));
        var slot = state + (small ? 0x90 : 0x140);
        var factors = (long*)(*(nint*)slot);
        if (bases == null || factors == null || resource >= *(int*)(state + 0x2AC) || resource >= *(int*)(slot + 0xC)) return 0;
        long twice = 2L * resource;
        var baseAmount = bases[twice];
        var t1 = unchecked(scale * factors[twice]) / 100000L;
        var t2 = unchecked(t1 * *(long*)(state + 0x3D8)) / 100000L;
        var fuel = *(int*)(*(nint*)(*(nint*)world.GameStatic + 0x60) + 0xD8);
        if (resource == fuel)
        {
            var owner = *(nint*)(state + 0x80);
            if (owner == 0) return 0;
            var country = LeafBypass.Country(*(nint*)world.GameState, world.TagToIndex, world.Countries, owner + 0xCC);
            if (country == 0) return 0;
            baseAmount = unchecked((Value(country + world.ModifierOfCountry, 0xDD, world.GetValue) + 100000L) * baseAmount) / 100000L;
        }
        return unchecked((baseAmount + t2) * ratio) / 100000L;
    }

    /// <summary>A modifier's value as CModifier::GetValue gives it: through the shadow when it is installed, else the game's function.</summary>
    internal static long Value(nint modifier, uint id, delegate* unmanaged<nint, nint, uint, nint> getValue)
    {
        if (ModifierShadow.Table != null) return ModifierShadow.Of(modifier, id);
        long value = 0;
        getValue(modifier, (nint)(&value), id);
        return value;
    }
}
