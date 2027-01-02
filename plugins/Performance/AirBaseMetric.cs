using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// An air base widget's metric. The game asks two leaves whether the widget's two flags are set; here the flags are
/// read directly, and the rest (the owner's virtual, the multiplier) is asked as before.
/// </summary>
internal sealed unsafe class AirBaseMetric
{
    [Function(CallingConventions.Microsoft)] internal delegate nint MetricFn(nint self, nint value, nint scaled);

    private static long* _multiplier = null!;
    private IHook<MetricFn>? _hook;

    /// <summary>Installs the virtual; without the game's two flag leaves it stays off.</summary>
    internal void Install(Logger log) => Part.Try(log, "the air base metric", () =>
    {
        var at = Sig.Find(Signatures.AirBaseMetric);
        var code = (byte*)at;
        // The function's .pdata entry ends before its product: the first 0xE8 bytes are read, as the reference does.
        Flags(Image.Game, code);
        _multiplier = Multiplier(Image.Game, code);
        _hook = Patches.Hook<MetricFn>(at, (self, value, scaled) => Metric(self, value, scaled, _multiplier));
    });

    /// <summary>
    /// Whether the function's first two calls (within its first 0x60 bytes) are the leaves that read the bytes at
    /// +0x24C and +0x24D of the widget less 0x10. Throws when they are not.
    /// </summary>
    internal static void Flags(Image image, byte* code)
    {
        var found = 0;
        for (var i = 0; i + 5 <= 0x60 && found < 2; i++)
        {
            if (code[i] != 0xE8) continue;
            var leaf = code + i + 5 + *(int*)(code + i + 1);
            if (!image.InCode((nint)leaf, 8)) throw new InvalidOperationException("the air base metric's first calls do not go to its flag leaves");
            if (leaf[0] != 0x0F || leaf[1] != 0xB6 || leaf[2] != 0x81 || leaf[3] != (byte)(0x4C + found) || leaf[4] != 0x02 || leaf[5] != 0 || leaf[6] != 0 || leaf[7] != 0xC3)
                throw new InvalidOperationException("the air base metric's flags are not read by two leaves");
            found++;
        }
        if (found != 2) throw new InvalidOperationException("the air base metric does not ask two flags");
    }

    /// <summary>The slot the metric is multiplied by: the imul rdx,[rip+disp32] among the function's first 0xE8 bytes, naming a place in the game's data. Throws when there is none.</summary>
    internal static long* Multiplier(Image image, byte* code)
    {
        for (var i = 0; i + 8 <= 0xE8; i++)
            if (code[i] == 0x48 && code[i + 1] == 0x0F && code[i + 2] == 0xAF && code[i + 3] == 0x15)
            {
                var slot = code + i + 8 + *(int*)(code + i + 4);
                if (image.InData((nint)slot, 8)) return (long*)slot;
            }
        throw new InvalidOperationException("the air base metric does not show its multiplier");
    }

    /// <summary>
    /// The widget's metric: nothing (0) without the object at +0x1E0, while the object at its +0xB8 has not the
    /// lowest bit of its byte at +0xD2, or while one of the widget's two bytes at +0x23C is set. Else the owner's
    /// (the widget less 0x10) virtual at +0x1B0 of its vtable gives the value into an out: the widget's int at +0x70
    /// becomes 1 and its long at +0x78 the value, the value goes to <paramref name="value"/>, and the value times the
    /// multiplier over 100000 to <paramref name="scaled"/>.
    /// </summary>
    internal static nint Metric(nint self, nint value, nint scaled, long* multiplier)
    {
        var p = *(nint*)(self + 0x1E0);
        if (p == 0 || (*(byte*)(*(nint*)(p + 0xB8) + 0xD2) & 1) == 0 || *(ushort*)(self + 0x23C) != 0)
        {
            *(long*)value = 0;
            return value;
        }
        var owner = self - 0x10;
        long metric = 0;
        ((delegate* unmanaged<nint, nint, nint>)(*(nint*)(*(nint*)owner + 0x1B0)))(owner, (nint)(&metric));
        *(long*)scaled = unchecked(metric * *multiplier) / 100000L;
        *(int*)(self + 0x70) = 1;
        *(long*)(self + 0x78) = metric;
        *(long*)value = metric;
        return value;
    }
}
