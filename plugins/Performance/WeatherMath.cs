using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A weather region's hourly value. The game works it out with fixed-point products and division instructions; here
/// the sums are the same without them, and the modifier is cleared and set through the game's functions as before.
/// While the game's weather log is on, the game's own pass runs.
/// </summary>
internal sealed unsafe class WeatherMath
{
    [Function(CallingConventions.Microsoft)] internal delegate void HourlyFn(nint region, int id, nint vector, int hour);

    /// <summary>What the value is worked out with, read from the game's code: the constant and the multiplier, the log's flag, and the modifier's clear, the definition's getter and the modifier's add.</summary>
    internal sealed class Parts(byte* logFlag, long* constant, long* multiplier, delegate* unmanaged<nint, void> clear, delegate* unmanaged<nint> definition,
        delegate* unmanaged<nint, nint, long, int, nint, nint> add)
    {
        internal readonly byte* LogFlag = logFlag;
        internal readonly long* Constant = constant, Multiplier = multiplier;
        internal readonly delegate* unmanaged<nint, void> Clear = clear;
        internal readonly delegate* unmanaged<nint> Definition = definition;
        internal readonly delegate* unmanaged<nint, nint, long, int, nint, nint> Add = add;
    }

    private static Parts _parts = null!;
    private IHook<HourlyFn>? _hook;

    /// <summary>Installs the leaf; without the game's parts it stays off.</summary>
    internal void Install(Logger log) => Part.Try(log, "the weather's hourly value", () =>
    {
        var at = Sig.Find(Signatures.WeatherHourly);
        _parts = Resolve(Image.Game, (byte*)at, (int)(Sig.Function(at).End - at));
        IHook<HourlyFn>? hook = null;
        hook = Patches.Hook<HourlyFn>(at, (region, id, vector, hour) =>
        {
            if (*_parts.LogFlag != 0) hook!.OriginalFunction(region, id, vector, hour);
            else Hourly(region, vector, hour, _parts);
        });
        _hook = hook;
    });

    /// <summary>
    /// The parts, read from the function's first <paramref name="within"/> bytes: the constant (the sub r8,[rip+disp32])
    /// and the multiplier (the imul r8,[rip+disp32]) in its data; the log's flag (the cmp byte ptr [rip+disp32],0);
    /// the modifier's clear (the call after lea rcx,[rdi+280h]), the definition's getter (the call after the jle over
    /// cmp qword ptr [rdi+240h],0) and the modifier's add (the call after mov rdx,[rax+58h]). Throws when one is not there.
    /// </summary>
    internal static Parts Resolve(Image image, byte* code, int within)
    {
        byte* logFlag = null;
        long* constant = null, multiplier = null;
        nint clear = 0, definition = 0, add = 0;
        for (var i = 0; i + 15 <= within; i++)
        {
            if (code[i] == 0x4C && code[i + 1] == 0x2B && code[i + 2] == 0x05) constant = (long*)(code + i + 7 + *(int*)(code + i + 3));
            if (code[i] == 0x4C && code[i + 1] == 0x0F && code[i + 2] == 0xAF && code[i + 3] == 0x05) multiplier = (long*)(code + i + 8 + *(int*)(code + i + 4));
            if (code[i] == 0x80 && code[i + 1] == 0x3D && code[i + 6] == 0) logFlag = code + i + 7 + *(int*)(code + i + 2);
            if (code[i] == 0x48 && code[i + 1] == 0x8D && code[i + 2] == 0x8F && *(int*)(code + i + 3) == 0x280 && code[i + 7] == 0xE8) clear = (nint)(code + i + 12 + *(int*)(code + i + 8));
            if (code[i] == 0x48 && code[i + 1] == 0x83 && code[i + 2] == 0xBF && *(int*)(code + i + 3) == 0x240 && code[i + 8] == 0x7E && code[i + 10] == 0xE8) definition = (nint)(code + i + 15 + *(int*)(code + i + 11));
            if (code[i] == 0x48 && code[i + 1] == 0x8B && code[i + 2] == 0x50 && code[i + 3] == 0x58 && code[i + 4] == 0xE8) add = (nint)(code + i + 9 + *(int*)(code + i + 5));
        }
        if (logFlag == null || constant == null || multiplier == null || !image.InData((nint)constant, 8) || !image.InData((nint)multiplier, 8) || !image.InCode(clear, 16) || !image.InCode(definition, 16) || !image.InCode(add, 16))
            throw new InvalidOperationException("the weather's hourly value does not show its constant, its multiplier, its log's flag and its modifier's functions");
        return new Parts(logFlag, constant, multiplier, (delegate* unmanaged<nint, void>)clear, (delegate* unmanaged<nint>)definition, (delegate* unmanaged<nint, nint, long, int, nint, nint>)add);
    }

    /// <summary>
    /// The region's value at the hour: the hour of the day names a row of three longs (24 bytes each from the region's
    /// start), and the vector's product with it, each over 100000, summed; less the constant, times the multiplier over 100000, and
    /// clamped to 0..100000 it goes to +0x240. The phase (+0x248 with the hour's fraction of the day, (the hour of the
    /// day * 100000 * 100000) / 2400000, kept to 0..100000) gives +0x260 as its 2400000ths over 10000000000, plus 1,
    /// worked out as times 3 over 12500. A value other than the one remembered at +0x268 clears the modifier at +0x280
    /// and, while above 0, adds it to the definition's (the getter's +0x58) modifier with -1, and is remembered.
    /// </summary>
    internal static void Hourly(nint region, nint vector, int hour, Parts parts)
    {
        var hourOfDay = hour % 24;
        var phase = *(long*)(region + 0x248) + (long)hourOfDay * 100000L * 100000L / 2400000L;
        phase -= phase / 100000L * 100000L;
        var row = (long*)(region + hourOfDay * 24L);
        var v = (long*)vector;
        var dot = unchecked(v[2] * row[2]) / 100000L + unchecked(v[1] * row[1]) / 100000L + unchecked(v[0] * row[0]) / 100000L;
        var value = unchecked((dot - *parts.Constant) * *parts.Multiplier) / 100000L;
        if (value < 0) value = 0;
        else if (value > 100000) value = 100000;
        *(long*)(region + 0x240) = value;
        *(int*)(region + 0x260) = (int)phase * 3 / 12500 + 1;
        if (*(long*)(region + 0x268) == value) return;
        parts.Clear(region + 0x280);
        var current = *(long*)(region + 0x240);
        if (current > 0) parts.Add(region + 0x280, *(nint*)(parts.Definition() + 0x58), current, -1, 0);
        *(long*)(region + 0x268) = *(long*)(region + 0x240);
    }
}
