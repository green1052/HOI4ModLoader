using System.Numerics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// An air base's two sums: the weighted planes and the supply of its wings. The game asks each wing group twice, and
/// each group walks its wings twice with the same checks; here both sums are worked out in one pass over the wings,
/// with a wing's asks (whether it is ordered, may fly and has fuel, and its stat) made to the game as before.
/// </summary>
internal sealed unsafe class AirBaseUpdate
{
    [Function(CallingConventions.Microsoft)] internal delegate void UpdateFn(nint airbase, nint manager, long capacity);

    /// <summary>
    /// What the sums are worked out with, read from the game's code: the three asks a wing without a mission must
    /// pass (its objects at +0x48, +0x90 and +0x90), its stat, the mission table's slot, the multiplier and the
    /// wing's supply field.
    /// </summary>
    internal sealed class Asks(delegate* unmanaged<nint, byte> order, delegate* unmanaged<nint, byte> mayFly, delegate* unmanaged<nint, byte> hasFuel,
        delegate* unmanaged<nint, nint, uint, nint> stat, long* table, long* multiplier, int supply)
    {
        internal readonly delegate* unmanaged<nint, byte> Order = order, MayFly = mayFly, HasFuel = hasFuel;
        internal readonly delegate* unmanaged<nint, nint, uint, nint> Stat = stat;
        internal readonly long* Table = table, Multiplier = multiplier;
        internal readonly int Supply = supply;
    }

    private static JitLayout _game = null!;
    private static Asks _asks = null!;
    private IHook<UpdateFn>? _hook;

    /// <summary>Installs the leaf; without the game's layout it stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the air bases' update", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the air bases' update", () =>
        {
            var at = Sig.Find(Signatures.AirBaseUpdate);
            _asks = Resolve(Image.Game, (byte*)at, (int)(Sig.Function(at).End - at));
            _hook = Patches.Hook<UpdateFn>(at, (airbase, manager, capacity) => Update(airbase, manager, capacity, *(nint*)_game.GameState, _game.TagToIndex, _asks));
        });
    }

    /// <summary>
    /// The asks, read from the update's first <paramref name="within"/> bytes: its two calls right before a sum is
    /// added (the planes' and the supply's per group) name the group functions; the planes' one asks the wing at +0x48
    /// and twice at +0x90, reads the mission table's slot and the multiplier, and asks the stat; the supply's one
    /// multiplies the wing's count by its supply field (a displacement from +0x400 to +0x800). Throws when one is
    /// not there.
    /// </summary>
    internal static Asks Resolve(Image image, byte* code, int within)
    {
        var planes = GroupFunction(code, within, 0xE0);
        var supply = GroupFunction(code, within, 0xE8);
        if (!image.InCode(planes, 1) || !image.InCode(supply, 1))
            throw new InvalidOperationException("the update does not call a wing group before it adds each of its sums");
        var p = (byte*)planes;
        nint order = 0, mayFly = 0, hasFuel = 0, stat = 0;
        long* table = null, multiplier = null;
        for (var i = 0; i + 22 <= 0x140; i++)
        {
            if (p[i] == 0x48 && p[i + 1] == 0x8D && p[i + 2] == 0x4B && p[i + 3] == 0x48 && p[i + 4] == 0xE8) order = planes + i + 9 + *(int*)(p + i + 5);
            if (p[i] == 0x48 && p[i + 1] == 0x8D && p[i + 2] == 0x8B && *(int*)(p + i + 3) == 0x90 && p[i + 7] == 0xE8)
            {
                if (mayFly == 0) mayFly = planes + i + 12 + *(int*)(p + i + 8);
                else if (hasFuel == 0) hasFuel = planes + i + 12 + *(int*)(p + i + 8);
            }
            if (p[i] == 0x48 && p[i + 1] == 0x8B && p[i + 2] == 0x05 && p[i + 7] == 0x45 && p[i + 8] == 0x33 && p[i + 9] == 0xC0 && p[i + 14] == 0x48 && p[i + 15] == 0x8B && p[i + 16] == 0xCB && p[i + 17] == 0xE8)
            {
                table = (long*)(planes + i + 7 + *(int*)(p + i + 3));
                stat = planes + i + 22 + *(int*)(p + i + 18);
            }
            if (p[i] == 0x48 && p[i + 1] == 0x0F && p[i + 2] == 0xAF && p[i + 3] == 0x0D && p[i + 8] == 0x48 && p[i + 9] == 0xF7 && p[i + 10] == 0xE9)
                multiplier = (long*)(planes + i + 8 + *(int*)(p + i + 4));
        }
        var wingSupply = 0;
        var s = (byte*)supply;
        for (var i = 0; i + 11 <= 0xE0; i++)
            if (s[i] == 0x48 && s[i + 1] == 0x0F && s[i + 2] == 0xAF && s[i + 3] == 0x83)
            {
                var displacement = *(int*)(s + i + 4);
                if (displacement >= 0x400 && displacement <= 0x800) { wingSupply = displacement; break; }
            }
        if (order == 0 || mayFly == 0 || hasFuel == 0 || stat == 0 || table == null || multiplier == null || wingSupply == 0 || !image.InCode(order, 1) || !image.InCode(stat, 1))
            throw new InvalidOperationException("the wing group's functions do not show the wing's asks, its stat, the mission table and the multiplier");
        return new Asks((delegate* unmanaged<nint, byte>)order, (delegate* unmanaged<nint, byte>)mayFly, (delegate* unmanaged<nint, byte>)hasFuel, (delegate* unmanaged<nint, nint, uint, nint>)stat, table, multiplier, wingSupply);
    }

    /// <summary>The function the update calls right before it adds a group's share to the sum at +<paramref name="sum"/>; 0 when there is none.</summary>
    private static nint GroupFunction(byte* code, int within, int sum)
    {
        for (var k = 0x10; k + 7 <= within; k++)
            if (code[k] == 0x48 && code[k + 1] == 0x01 && code[k + 2] == 0x87 && *(int*)(code + k + 3) == sum)
                for (var back = 5; back <= 18 && k >= back; back++)
                    if (code[k - back] == 0xE8)
                        return (nint)(code + k - back + 5 + *(int*)(code + k - back + 1));
        return 0;
    }

    /// <summary>
    /// The update: the sums at +0xE0 and +0xE8 are cleared, and nothing more is done (with the capacity at +0xD8
    /// cleared too) without the country's data for the base's tag at +0xB0 (the manager's array at +0x30), with its
    /// long at +0xD0 not above 0, or while the manager's object at +0x68 has its byte at +0x864 set. Else the
    /// capacity goes to +0xD8 and every wing of the groups at +0xB8 (the count at +0xC4) counts: one with a mission
    /// (the int at +0xA4) takes its planes at +0x170 and the mission; one without must have the flag at +0xA0's bit
    /// 11, no byte at +0x79, its int at +0x64 not below its int at +0x60, and pass the three asks, and takes its
    /// planes at +0x7C and the mission 0x800. Its planes times its stat times the multiplier over 100000, times the
    /// mission table's entry of the mission's highest bit over 100000, go to the planes' sum; its planes at +0x7C
    /// times its supply field, with 100000 multiplied in and divided out again, to the supply's.
    /// </summary>
    internal static void Update(nint airbase, nint manager, long capacity, nint gameState, int tagToIndex, Asks asks)
    {
        *(long*)(airbase + 0xE0) = 0;
        *(long*)(airbase + 0xE8) = 0;
        var data = ((nint*)(*(nint*)(manager + 0x30)))[LeafBypass.Index(gameState, tagToIndex, airbase + 0xB0)];
        var other = *(nint*)(manager + 0x68);
        if (data == 0 || *(long*)(data + 0xD0) <= 0 || (other != 0 && *(byte*)(other + 0x864) != 0))
        {
            *(long*)(airbase + 0xD8) = 0;
            return;
        }
        *(long*)(airbase + 0xD8) = capacity;
        long planes = 0, supply = 0;
        var table = asks.Table;
        var multiplier = *asks.Multiplier;
        var groups = (nint*)(*(nint*)(airbase + 0xB8));
        for (int g = 0, nGroups = *(int*)(airbase + 0xC4); g < nGroups; g++)
        {
            var group = (byte*)groups[g];
            var wings = (nint*)(*(nint*)(group + 0x28));
            for (int w = 0, nWings = *(int*)(group + 0x34); w < nWings; w++)
            {
                var wing = (byte*)wings[w];
                var mission = *(uint*)(wing + 0xA4);
                int count;
                if (mission != 0) count = *(int*)(wing + 0x170);
                else
                {
                    if ((*(uint*)(wing + 0xA0) >> 11 & 1) == 0 || *(byte*)(wing + 0x79) != 0 || *(int*)(wing + 0x64) < *(int*)(wing + 0x60)) continue;
                    if (asks.Order((nint)(wing + 0x48)) != 0 || asks.MayFly((nint)(wing + 0x90)) == 0 || asks.HasFuel((nint)(wing + 0x90)) == 0) continue;
                    count = *(int*)(wing + 0x7C);
                    mission = 0x800;
                }
                long stat = 0;
                asks.Stat((nint)wing, (nint)(&stat), 0);
                var scaled = unchecked(count * stat * multiplier) / 100000L;
                planes += unchecked(scaled * table[BitOperations.Log2(mission)]) / 100000L;
                supply += unchecked(unchecked(*(int*)(wing + 0x7C) * *(long*)(wing + asks.Supply)) * 100000L) / 100000L;
            }
        }
        *(long*)(airbase + 0xE0) = planes;
        *(long*)(airbase + 0xE8) = supply;
    }
}
