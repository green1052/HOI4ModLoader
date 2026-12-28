using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The supply update's worker share that weighs a province's units: for each province of its range a byte of the
/// context's flags is set from the province's units, as the game does: a unit of the country's own sets bit 0, an
/// ally's counts towards a threshold and sets bit 1 once it is reached, and bit 2 when the units the context
/// names are among the allies'. The threshold is the province's need times the count of its units. A unit's
/// country is read from the tag table once, where the game asks for it twice through its own functions.
/// </summary>
internal sealed unsafe class SupplyUnitWeight
{
    [Function(CallingConventions.Microsoft)] internal delegate void BodyFn(nint context, nint range);

    private static JitLayout _game = null!;
    private long* _multiplier;
    private int _need, _value;
    private IHook<BodyFn>? _hook;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the units' supply weight", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the units' supply weight", () =>
        {
            // The pattern lies in the body, the piece the head falls into once it has read its range: the head is the function that ends where the body begins.
            var (body, _) = Sig.Function(Sig.Find(Signatures.SupplyUnitWeight));
            var (head, till) = Sig.Function(body - 1);
            if (body == 0 || till != body) throw new InvalidOperationException("the weight's head does not end where its body begins");
            var code = (byte*)head;
            // mov rax,[r12+d]: the value a province's units need; mov r10,[r12+d]: the one above which every unit counts.
            _need = Offset(code, [0x49, 0x8B, 0x84, 0x24], 0x80, 0xD0);
            _value = Offset(code, [0x4D, 0x8B, 0x94, 0x24], 0x90, 0xE0);
            if (_value != _need + 0x10) throw new InvalidOperationException("the province's two weight values are not 0x10 apart");
            // imul rcx,[d]: the global the need scales with.
            ReadOnlySpan<byte> imul = [0x48, 0x0F, 0xAF, 0x0D];
            for (var i = 0; i + imul.Length + 4 <= 0x100; i++)
                if (new ReadOnlySpan<byte>(code + i, imul.Length).SequenceEqual(imul)) { _multiplier = (long*)(code + i + imul.Length + 4 + *(int*)(code + i + imul.Length)); break; }
            if (_multiplier == null) throw new InvalidOperationException("the weight's multiplier is not read in the first 0x100 bytes");
            _hook = Patches.Hook<BodyFn>(head, Weigh);
        });
    }

    /// <summary>The displacement of the first instruction at <paramref name="code"/> with the opcode that names a field in the range.</summary>
    private static int Offset(byte* code, byte[] opcode, int least, int most)
    {
        for (var i = 0; i + opcode.Length + 4 <= 0x100; i++)
        {
            if (!new ReadOnlySpan<byte>(code + i, opcode.Length).SequenceEqual(opcode)) continue;
            var field = *(int*)(code + i + opcode.Length);
            if (field >= least && field <= most && (field & 7) == 0) return field;
        }
        throw new InvalidOperationException($"the weight does not read {Convert.ToHexString(opcode)} in its first 0x100 bytes");
    }

    private void Weigh(nint context, nint range)
    {
        var cur = *(int*)range;
        var end = *(int*)(range + 4);
        if (cur == end) return;
        var ctx = *(byte**)context;
        var map = *(byte**)ctx;
        var provinces = *(int*)(map + 0x2EC);
        var list = *(byte***)(map + 0x2E0);
        var flags = *(byte**)(ctx + 8);
        var tag = *(uint*)(ctx + 0x10);
        var allied = *(byte**)(ctx + 0x18);
        var targetCountry = *(int*)(ctx + 0x20);
        var target = *(ulong*)(ctx + 0x28);
        var multiplier = *_multiplier;
        var table = *(uint**)(*(nint*)_game.GameState + _game.TagToIndex);
        var country = tag != 0 ? table[tag] : 0;
        for (; cur != end; cur++)
        {
            var province = cur >= 1 && cur < provinces ? list[cur] : null;
            flags[cur] = province == null ? (byte)0 : Province(province, allied, tag, country, targetCountry, target, multiplier, table, _need, _value);
        }
    }

    /// <summary>
    /// The threshold of allied units: the count times the need times the multiplier, over 100000 twice with the
    /// game's multiplication in 64 bits, the second division rounded down, and at least 1.
    /// </summary>
    internal static int Threshold(int count, long need, long multiplier)
    {
        var product = unchecked(count * need * multiplier) / 100000;
        var whole = product / 100000;
        if (product - whole * 100000 < 0) whole--;
        return (int)whole < 1 ? 1 : (int)whole;
    }

    /// <summary>
    /// A province's flags. Without a need (the int64 at <paramref name="need"/>) above 0 they are 0: the threshold
    /// comes from the count of units (at +0x24). Over the units (the pointers at +0x18): a unit below the value at
    /// <paramref name="value"/> counts only when its definition's byte at +0xD2 has bit 0; a unit of the country's own
    /// sets bit 0; an ally's (the look-up table at the context) counts towards the threshold and, once it is reached,
    /// sets bit 1, with bit 2 when a unit of the target's country (at +0x188 through the tag table) with the target's
    /// value (at +0xD0) was among them. Allies without the threshold reached give 2, or 6 with the target, as the
    /// game's last look does.
    /// </summary>
    internal static byte Province(byte* province, byte* allied, uint tag, uint country, int targetCountry, ulong target, long multiplier, uint* table, int need, int value)
    {
        var held = *(long*)(province + need);
        if (held <= 0) return 0;
        var count = *(int*)(province + 0x24);
        var above = *(long*)(province + value);
        var units = *(byte***)(province + 0x18);
        var end = units + count;
        var threshold = Threshold(count, held, multiplier);

        byte flags = 0;
        byte hasTarget = 0;
        int allies = 0;
        for (var unit = units; unit != end; unit++)
        {
            var u = *unit;
            if (above < 100000 && (((*(byte**)(u + 0xB8))[0xD2] & 1) == 0)) continue;
            var unitTag = *(uint*)(u + 0x188);
            var unitCountry = unitTag != 0 ? table[unitTag] : 0;
            if (tag == unitTag || (tag != 0 && unitTag != 0 && country == unitCountry))
            {
                flags |= 1;
                if (flags == 7) break;
                continue;
            }
            if (allied[unitCountry] == 0) continue;
            allies++;
            if (hasTarget == 0 && unitCountry == (uint)targetCountry && *(ulong*)(u + 0xD0) == target) hasTarget = 1;
            if (allies >= threshold)
            {
                flags |= 2;
                if (hasTarget != 0) flags |= 4;
            }
            if (flags == 7) break;
        }
        if (allies > 0 && flags == 0) flags = hasTarget != 0 ? (byte)6 : (byte)2;
        return flags;
    }
}
