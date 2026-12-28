using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Whether a supply connection may run from one province to another across an adjacency (the function behind the
/// log scope "adjacency.tick"): the game's own decision, made without the log scope it opens for every ask and the
/// debug message helpers around it. The same game functions answer the edge, the passes, the sea zones and the
/// rules; the country of the asking tag is read from the tag table.
/// </summary>
internal sealed unsafe class NavalSupplyAdj
{
    [Function(CallingConventions.Microsoft)] internal delegate int AdjacentFn(byte* from, byte* to, byte* context);

    /// <summary>The game functions the decision asks: the edge of two provinces, whether an item may pass a tag, a country's strategic navy, two sea zone checks, a rule check and whether an object may pass a context.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Helpers
    {
        internal delegate* unmanaged<byte*, byte*, byte*> Edge;
        internal delegate* unmanaged<byte*, byte*, byte> PassItem;
        internal delegate* unmanaged<byte*, byte*> StrategicNavy;
        internal delegate* unmanaged<byte*, byte*, int> SeaZone;
        internal delegate* unmanaged<byte*, byte*, void*, byte> SeaItem;
        internal delegate* unmanaged<byte*, byte*, byte, byte> Rule;
        internal delegate* unmanaged<byte*, byte*, byte> PassObject;
    }

    private static JitLayout _game = null!;
    private static Helpers _helpers;
    private static int _valid, _seaZone;
    private IHook<AdjacentFn>? _hook;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the naval supply connection", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the naval supply connection", () =>
        {
            var at = Sig.Find(Signatures.NavalSupplyAdj);
            _valid = Offset(at, [0x48, 0x83, 0xBA], 0x90, 0xD0, 0x1D0);
            var zone = Offset(at, [0x4C, 0x8B, 0xB6], 0xD0, 0x130, 0x1D0);
            // mov r14,[rsi+d]; mov r15,[rdi+d]: the two provinces' sea zones at the same offset.
            var second = Offset(at, [0x4D, 0x8B, 0xBF], 0xD0, 0x130, 0x1D0);
            if (zone != second) throw new InvalidOperationException("the two provinces' sea zones are not at one offset");
            _seaZone = zone;
            _helpers = new Helpers
            {
                Edge = (delegate* unmanaged<byte*, byte*, byte*>)Sig.Find(Signatures.NavalAdjEdge),
                PassItem = (delegate* unmanaged<byte*, byte*, byte>)Sig.Find(Signatures.NavalAdjPassItem),
                SeaZone = (delegate* unmanaged<byte*, byte*, int>)Sig.Find(Signatures.NavalAdjSeaZone),
                SeaItem = (delegate* unmanaged<byte*, byte*, void*, byte>)Sig.Find(Signatures.NavalAdjSeaItem),
                Rule = (delegate* unmanaged<byte*, byte*, byte, byte>)Sig.Find(Signatures.NavalAdjRule),
                PassObject = (delegate* unmanaged<byte*, byte*, byte>)Sig.Find(Signatures.NavalAdjPassObject),
                StrategicNavy = (delegate* unmanaged<byte*, byte*>)StrategicNavy(at),
            };
            _hook = Patches.Hook<AdjacentFn>(at, (from, to, context) => Adjacent(from, to, context, _helpers, *(uint**)(*(byte**)_game.GameState + _game.TagToIndex), *(byte***)(*(byte**)_game.GameState + _game.Countries), _valid, _seaZone));
        });
    }

    /// <summary>
    /// The country's strategic navy: in the function the call after the country of a tag is looked up (call; mov
    /// rcx,rax; call), the second call.
    /// </summary>
    private static nint StrategicNavy(nint at)
    {
        var country = Sig.Find(Signatures.CountryOfTag);
        for (var i = 0x30; i + 14 <= 0x3C2; i++)
        {
            var code = (byte*)at + i;
            if (code[0] != 0xE8 || code[5] != 0x48 || code[6] != 0x8B || code[7] != 0xC8 || code[8] != 0xE8) continue;
            if (at + i + 5 + *(int*)(code + 1) != country) continue;
            return at + i + 13 + *(int*)(code + 9);
        }
        throw new InvalidOperationException("the naval supply connection does not look a country's navy up as expected");
    }

    /// <summary>The displacement of the first instruction at <paramref name="at"/> with the opcode, a field in the range.</summary>
    private static int Offset(nint at, byte[] opcode, int least, int most, int window)
    {
        for (var i = 0; i + opcode.Length + 4 <= window; i++)
        {
            if (!new ReadOnlySpan<byte>((byte*)at + i, opcode.Length).SequenceEqual(opcode)) continue;
            var field = *(int*)((byte*)at + i + opcode.Length);
            if (field >= least && field <= most && (field & 7) == 0) return field;
        }
        throw new InvalidOperationException($"the naval supply connection does not read {Convert.ToHexString(opcode)} in its first {window:X} bytes");
    }

    /// <summary>
    /// The decision. Without a goal province, or with one whose naval value (at the decoded offset) is not above 0:
    /// 2. From nowhere (a source province that is null) the asking tag's (at +8) strategic navy decides over its
    /// states (the array at +0xB0) for the goal's id (at +0x58): a state of 2 refuses (0), of 1 passes without the
    /// context's byte at +0x58 (1), anything else is 3. Else the adjacency's edge of the two provinces: none, or
    /// one without bit 1, refuses. With a tag above 0 the edge's items (at +0x40, the count at +0x4C) must pass it
    /// when the edge's byte at +0x58 is 0 (2 when none does), the navy's states refuse a 2 at either province, a 1
    /// at the source, or at the goal when it is not the context's province (at +0x60), passes only without the
    /// context's byte at +0x58 and flags the answer as 1, and the sea zones of both provinces (at the decoded
    /// offset) are checked against the tag with the context's items (at +0x10, the count at +0x1C). The edge's rules
    /// (at +0x10, the count at +0x1C) are gone through while its byte at +0x58 is 0: a rule of kind 1 needs both
    /// contexts' checks or passes, any other kind a pass for both contexts or no object at all; none passing gives
    /// 2. The answer is 1 when flagged, else 3.
    /// </summary>
    internal static int Adjacent(byte* from, byte* to, byte* context, Helpers helpers, uint* table, byte** countries, int valid, int seaZone)
    {
        if (to == null || *(long*)(to + valid) <= 0) return 2;
        var tag = *(uint*)(context + 8);
        if (from == null)
        {
            if ((int)tag <= 0) return 3;
            var states = *(byte**)(helpers.StrategicNavy(countries[table[tag]]) + 0xB0);
            var state = states[*(int*)(to + 0x58)];
            if (state == 2) return 0;
            if (state == 1) return context[0x58] == 0 ? 1 : 0;
            return 3;
        }

        var edge = helpers.Edge(from, to);
        if (edge == null || (edge[0] & 2) == 0) return 0;
        byte flag = 0;
        if ((int)tag > 0)
        {
            if (edge[0x58] == 0)
            {
                var items = *(byte***)(edge + 0x40);
                var count = *(int*)(edge + 0x4C);
                var ok = false;
                for (var i = 0; i < count; i++)
                    if (helpers.PassItem(items[i], context + 8) != 0) { ok = true; break; }
                if (!ok) return 2;
            }

            var states = *(byte**)(helpers.StrategicNavy(countries[table[tag]]) + 0xB0);
            var goalState = states[*(int*)(to + 0x58)];
            if (goalState == 2) return 0;
            var sourceState = states[*(int*)(from + 0x58)];
            if (sourceState == 2) return 0;
            if (sourceState == 1 || (*(byte**)(context + 0x60) != to && goalState == 1))
            {
                flag = 1;
                if (context[0x58] != 0) return 0;
            }

            var zoneItems = *(int*)(context + 0x1C);
            if (zoneItems != 0)
            {
                var goalZone = *(byte**)(to + seaZone);
                var sourceZone = *(byte**)(from + seaZone);
                if (helpers.SeaZone(goalZone, context + 8) == 2 || helpers.SeaZone(sourceZone, context + 8) == 2) return 0;
                var list = *(byte**)(context + 0x10);
                for (var i = 0; i < zoneItems; i++)
                    if (helpers.SeaItem(goalZone, context + 8, list + (long)i * 8) != 0) return 0;
                for (var i = 0; i < zoneItems; i++)
                    if (helpers.SeaItem(sourceZone, context + 8, list + (long)i * 8) != 0) return 0;
            }
        }

        if (edge[0x58] == 0)
        {
            var count = *(int*)(edge + 0x1C);
            var rules = *(byte***)(edge + 0x10);
            var passed = false;
            for (var i = 0; i < count; i++)
            {
                var rule = rules[i];
                var obj = *(byte**)rule;
                if (rule[0x10] == 1)
                {
                    if (helpers.Rule(context, rule, 1) != 0) continue;
                    if (obj != null && helpers.PassObject(obj, context) == 0) continue;
                    if (helpers.Rule(context + 4, rule, 1) != 0) continue;
                    if (obj != null && helpers.PassObject(obj, context + 4) == 0) continue;
                    passed = true;
                    break;
                }
                if (obj == null) { passed = true; break; }
                if (helpers.PassObject(obj, context) == 0) continue;
                if (helpers.PassObject(obj, context + 4) != 0) { passed = true; break; }
            }
            if (!passed) return 2;
        }

        return flag != 0 ? 1 : 3;
    }
}
