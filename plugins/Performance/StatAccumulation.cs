using System.Runtime.Intrinsics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A unit's statistics are added into a division's, or the larger of the two is kept: each of the 79 statistics gets
/// the unit's share times the modifier, with the exceptions the game makes for a few of them, all in fixed point of
/// 100000. The shares are read four at a time, and a group that is all zero is passed over.
/// </summary>
internal sealed unsafe class StatAccumulation
{
    [Function(CallingConventions.Microsoft)] internal delegate void AccumFn(nint dst, nint mod, nint src, long scaleA, long scaleB, byte takeMax, byte skipStat3, byte allowStat3e, int divCount);

    private const int Stats = 0x4F, Offset = 12, Stat3e = 0x3F, Before3e = 0x3D, Stat45 = 0x46, Stat41 = 0x42, Plain = 0x10;

    private IHook<AccumFn>? _hook;

    internal void Install(Logger log)
    {
        Part.Try(log, "the accumulation of a unit's statistics", () =>
        {
            var code = (byte*)Sig.Find(Signatures.StatAccumulation);
            // The loop ends after the 79th statistic, and the one before the 3E takes its modifier from the 3E's.
            if (code[0x1DD] != 0x83 || code[0x1DE] != 0xFB || code[0x1DF] != Stats
                || code[0xC7] != 0x83 || code[0xC8] != 0xFB || code[0xC9] != Before3e || code[0xCC] != 0x49 || code[0xCD] != 0x8B || code[0xCE] != 0x90)
                throw new InvalidOperationException("the statistics are not where they were expected");
            _hook = Patches.Hook<AccumFn>((nint)code, Accumulate);
        });
    }

    /// <summary>
    /// Adds the 79 shares at <paramref name="src"/> into the statistics at +0x60 of <paramref name="dst"/>, each
    /// times the modifier at +0x60 of <paramref name="mod"/>; with <paramref name="takeMax"/> the larger is kept.
    /// </summary>
    internal static void Accumulate(nint dst, nint mod, nint src, long scaleA, long scaleB, byte takeMax, byte skipStat3, byte allowStat3e, int divCount)
    {
        unchecked
        {
            var shares = (long*)src;
            var into = (long*)(dst + Offset * 8);
            var modifiers = (long*)(mod + Offset * 8);
            var stat45 = *(long*)(dst + 2 * 8);
            var i = 0;
            for (; i + 4 <= Stats; i += 4)
            {
                if (Vector128.EqualsAny(Vector128.BitwiseOr(Vector128.LoadUnsafe(ref shares[i]), Vector128.LoadUnsafe(ref shares[i + 2])), Vector128<long>.Zero))
                    for (var k = 0; k < 4; k++) One(i + k);
            }
            for (; i < Stats; i++) One(i);

            void One(int i)
            {
                var share = shares[i];
                if (share == 0 || i == Stat3e && allowStat3e == 0 || i == 3 && skipStat3 != 0) return;
                var d = Scaled(i, share, modifiers[i], modifiers[Stat3e], scaleA, scaleB, stat45, divCount);
                if (takeMax != 0) { if (into[i] < d) into[i] = d; }
                else into[i] += d;
            }
        }
    }

    /// <summary>
    /// One statistic's contribution: the share times the modifier (one more than its value) and the two scales, with
    /// the game's exceptions: the 3E takes the second scale instead of the first scale's result; the one before it
    /// takes its modifier from the 3E's; the 45th takes the division's own multiplier and no second scale; the 16th
    /// takes no second scale; the 41st is divided by the count instead.
    /// </summary>
    internal static long Scaled(int i, long share, long modifier, long modifier3e, long scaleA, long scaleB, long stat45, int divCount)
    {
        unchecked
        {
            var v = SqrtMemo.Div((modifier + 100000) * scaleA, 14);
            if (i == Stat3e) v = SqrtMemo.Div(v * scaleB, 14);
            else if (i == Before3e) v = SqrtMemo.Div(SqrtMemo.Div((modifier3e + 100000) * v, 14) * scaleB, 14);
            else if (i == Stat45) v = SqrtMemo.Div(v * stat45, 14);
            else if (i == Plain) { }
            else if (i == Stat41)
            {
                var den = (long)divCount * 100000;
                v = den != 0 && (ulong)(v + 0x7FFFFFFFFFFFFFFE) <= 0xFFFFFFFFFFFFFFFC ? v * 100000 / den : 0xFFFFFFFF;
            }
            else v = SqrtMemo.Div(v * scaleB, 14);
            return SqrtMemo.Div(v * share, 14);
        }
    }
}
