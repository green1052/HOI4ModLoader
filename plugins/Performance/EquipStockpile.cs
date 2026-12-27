using System.Runtime.Intrinsics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A country's equipment stockpile is an array of pairs (the equipment's archetype, how many there are). Whether
/// it is all zero, and how much of an equipment there is, is read two pairs at a time. An equipment whose archetype
/// is missing or does not count (its byte at +0x10) has nothing in the stockpile.
/// </summary>
internal sealed unsafe class EquipStockpile
{
    [Function(CallingConventions.Microsoft)] internal delegate byte AllZeroFn(nint stockpile);
    [Function(CallingConventions.Microsoft)] internal delegate nint AmountFn(nint stockpile, nint result, nint equipment);

    private const int Entries = 0x08, Count = 0x14, Counts = 0x10;

    /// <summary>The archetype's field in an equipment, read from the game's own lookup.</summary>
    private int _archetype;

    internal void Install(Logger log)
    {
        Part.Try(log, "the stockpile's all zero", () => _zero = Patches.Hook<AllZeroFn>(Sig.Find(Signatures.StockpileAllZero), AllZero));
        Part.Try(log, "the stockpile's amount", () =>
        {
            var at = Sig.Find(Signatures.StockpileAmount);
            // The lookup begins with the archetype's read: mov r9,[rax+field].
            var code = (byte*)at;
            if (code[0] != 0x4D || code[1] != 0x8B || code[2] != 0x88) throw new InvalidOperationException("the stockpile's amount does not begin with the archetype's read");
            _archetype = *(int*)(code + 3);
            if (_archetype is < 0x400 or > 0x800) throw new InvalidOperationException("the archetype's field is not where it was expected");
            _amount = Patches.Hook<AmountFn>(at, Amount);
        });
    }

    private IHook<AllZeroFn>? _zero;
    private IHook<AmountFn>? _amount;

    private static byte AllZero(nint stockpile)
    {
        var count = *(int*)(stockpile + Count);
        return count <= 0 || SecondAllZero(*(nint*)(stockpile + Entries), count) ? (byte)1 : (byte)0;
    }

    private nint Amount(nint stockpile, nint result, nint equipment)
    {
        *(long*)result = 0;
        var archetype = *(nint*)(equipment + _archetype);
        if (archetype == 0 || *(byte*)(archetype + Counts) == 0) return result;
        var count = *(int*)(stockpile + Count);
        if (count > 0 && First(*(nint*)(stockpile + Entries), count, archetype, out var amount)) *(long*)result = amount;
        return result;
    }

    /// <summary>Whether every pair's second (how many) is zero, two pairs at a time; the second is the upper half of each pair.</summary>
    internal static bool SecondAllZero(nint entries, int count)
    {
        var pairs = (ulong*)entries;
        var i = 0;
        for (; i + 2 <= count; i += 2)
            if ((Vector128.Equals(Vector128.LoadUnsafe(ref pairs[2 * i]), Vector128<ulong>.Zero).ExtractMostSignificantBits() & 0b10) == 0
                || (Vector128.Equals(Vector128.LoadUnsafe(ref pairs[2 * i + 2]), Vector128<ulong>.Zero).ExtractMostSignificantBits() & 0b10) == 0) return false;
        return i >= count || pairs[2 * i + 1] == 0;
    }

    /// <summary>The amount of the first pair whose first is the archetype, two pairs at a time; false when there is none.</summary>
    internal static bool First(nint entries, int count, nint archetype, out long amount)
    {
        var pairs = (nint*)entries;
        var wanted = Vector128.Create(archetype);
        var i = 0;
        for (; i + 2 <= count; i += 2)
        {
            if ((Vector128.Equals(Vector128.LoadUnsafe(ref pairs[2 * i]), wanted).ExtractMostSignificantBits() & 1) != 0) { amount = *(long*)(pairs + 2 * i + 1); return true; }
            if ((Vector128.Equals(Vector128.LoadUnsafe(ref pairs[2 * i + 2]), wanted).ExtractMostSignificantBits() & 1) != 0) { amount = *(long*)(pairs + 2 * i + 3); return true; }
        }
        if (i < count && pairs[2 * i] == archetype) { amount = *(long*)(pairs + 2 * i + 1); return true; }
        amount = 0;
        return false;
    }
}
