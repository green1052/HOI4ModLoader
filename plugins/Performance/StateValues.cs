using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Two values of a state the game works out without a tooltip: the value of a modifier for a tag, found in the state's
/// table of (tag, modifier) buckets, and the base amount of a resource, found in the state's list of (amount, resource)
/// pairs. Here each is looked up directly; with a tooltip the game is asked, as it builds the text.
/// </summary>
internal sealed unsafe class StateValues
{
    [Function(CallingConventions.Microsoft)] internal delegate nint ModFn(nint state, nint result, nint tag, uint modifier, nint tooltip, nint a6, nint a7);
    [Function(CallingConventions.Microsoft)] internal delegate nint BaseFn(nint state, nint result, nint resource, nint tooltip);

    private delegate* unmanaged<nint, nint, uint, nint> _getValue;
    private static JitLayout _game = null!;
    private IHook<ModFn>? _mod;
    private IHook<BaseFn>? _base;

    /// <summary>Installs the two leaves, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the state's values", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the state's modifier value", () =>
        {
            var at = Sig.Find(Signatures.StateModifierValue);
            // CModifier::GetValue(modifier, out, id) is the function's one call to it, made once the bucket is found (+0xEE in 1.20.2.1; the tooltip's work follows).
            var call = Called((byte*)at, (int)(Sig.Function(at).End - at), Sig.Find(Signatures.ModifierGetValue));
            _getValue = (delegate* unmanaged<nint, nint, uint, nint>)(call + 5 + *(int*)(call + 1));
            _mod = Patches.Hook<ModFn>(at, Modifier);
        });
        Part.Try(log, "the state's resource base", () => _base = Patches.Hook<BaseFn>(Sig.Find(Signatures.StateResourceBase), Resource));
    }

    /// <summary>
    /// The one call (E8 rel32) among the function's first <paramref name="within"/> bytes that goes to
    /// <paramref name="target"/>; throws when there is none, or more than one.
    /// </summary>
    internal static byte* Called(byte* at, int within, nint target)
    {
        byte* found = null;
        for (var i = 0; i + 5 <= within; i++)
            if (at[i] == 0xE8 && (nint)(at + i + 5) + *(int*)(at + i + 1) == target)
            {
                if (found != null) throw new InvalidOperationException("two calls go to the same function");
                found = at + i;
            }
        if (found == null) throw new InvalidOperationException("no call goes to the function");
        return found;
    }

    private nint Modifier(nint state, nint result, nint tag, uint modifier, nint tooltip, nint a6, nint a7)
    {
        if (tooltip != 0) return _mod!.OriginalFunction(state, result, tag, modifier, tooltip, a6, a7);
        return _getValue(Bucket(state, tag, *(nint*)_game.GameState, _game.TagToIndex), result, modifier);
    }

    private nint Resource(nint state, nint result, nint resource, nint tooltip)
    {
        if (tooltip != 0) return _base!.OriginalFunction(state, result, resource, tooltip);
        *(long*)result = Base(state, resource);
        return result;
    }

    /// <summary>
    /// The modifier holding a tag's value: the buckets at +0x8D0 of 0xD0 bytes (the mask at +0x8DC) are probed from the
    /// tag's index and mask while the bucket's probe count (the byte at +4) allows it, for the tag itself or one of the
    /// same country; a found bucket's modifier is at +0x20, otherwise it is the state's own at +0x558.
    /// </summary>
    internal static nint Bucket(nint state, nint tag, nint gameState, int tagToIndex)
    {
        var raw = *(uint*)tag;
        var index = raw == 0 ? 0u : LeafBypass.Index(gameState, tagToIndex, tag);
        var buckets = *(nint*)(state + 0x8D0);
        var mask = *(int*)(state + 0x8DC);
        var own = state + 0x558;
        if (buckets == 0 || mask < 0) return own;
        var bucket = (byte*)buckets + (int)(index & (uint)mask) * 0xD0L;
        var probe = 1u;
        if (bucket[4] < probe || bucket[4] == 0xFF) return own;
        do
        {
            var other = *(uint*)(bucket + 8);
            if (other == raw || (raw != 0 && other != 0 && LeafBypass.Index(gameState, tagToIndex, (nint)(bucket + 8)) == index)) return (nint)(bucket + 0x20);
            bucket += 0xD0;
            probe++;
        } while (probe <= bucket[4] && bucket[4] != 0xFF);
        return own;
    }

    /// <summary>The base amount of a resource in the state's list of 16-byte (amount, resource id) pairs (at +0xF8 of the state's definition, the count at +0x104); 0 when it is not there.</summary>
    internal static long Base(nint state, nint resource)
    {
        var definition = *(nint*)(state + 0x30);
        var entry = (byte*)*(nint*)(definition + 0xF8);
        var key = *(int*)(resource + 8);
        for (int i = 0, n = *(int*)(definition + 0x104); i < n; i++, entry += 16)
            if (*(int*)(entry + 8) == key) return *(long*)entry;
        return 0;
    }
}
