using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The weather's hourly value on paper: the dot, the clamped value, the phase, and when the modifier is cleared and set; the parts of the game's code the leaf reads.</summary>
public unsafe class WeatherMathTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private static readonly List<string> Calls = [];
    private static readonly nint DefinitionObject = (nint)NativeMemory.AllocZeroed(0x60);
    static WeatherMathTests() => *(nint*)(DefinitionObject + 0x58) = DefinitionObject + 0x10;   // the definition the getter's object names

    [UnmanagedCallersOnly] private static void Clear(nint modifier) => Calls.Add("clear");
    [UnmanagedCallersOnly] private static nint Definition() => DefinitionObject;
    [UnmanagedCallersOnly] private static nint Add(nint modifier, nint definition, long value, int other, nint tooltip)
    {
        Calls.Add($"add {definition == DefinitionObject + 0x10} {value} {other} {tooltip}");
        return modifier;
    }

    [Fact]
    public void TheValueIsTheDotLessTheConstantTimesTheMultiplierClampedAndThePhaseTheHoursFractionOfTheDay()
    {
        var memory = (nint)NativeMemory.AllocZeroed(0x300);
        var vector = (nint)NativeMemory.AllocZeroed(24);
        var numbers = (nint)NativeMemory.AllocZeroed(16);                            // the constant and the multiplier, outside the frame
        try
        {
            *(long*)numbers = 100000; *(long*)(numbers + 8) = 50000;
            var parts = new WeatherMath.Parts(null, (long*)numbers, (long*)(numbers + 8), (delegate* unmanaged<nint, void>)&Clear, (delegate* unmanaged<nint>)&Definition, (delegate* unmanaged<nint, nint, long, int, nint, nint>)&Add);
            var row = (long*)(memory + 5 * 24);                                       // the row of the hour 5
            row[0] = 100000; row[1] = 200000; row[2] = 300000;
            ((long*)vector)[0] = 50000; ((long*)vector)[1] = 25000; ((long*)vector)[2] = 10000;
            *(long*)(memory + 0x248) = 99900;
            Calls.Clear();
            WeatherMath.Hourly(memory, vector, 29, parts);                            // the hour 29 is the hour 5 of its day
            Assert.Equal(15000, *(long*)(memory + 0x240));                            // (30000 + 50000 + 50000 - 100000) * 50000 / 100000
            Assert.Equal(5, *(int*)(memory + 0x260));                                 // (99900 + 20833) mod 100000 = 20733; 20733 * 3 / 12500 + 1
            Assert.Equal(15000, *(long*)(memory + 0x268));
            Assert.Equal(new[] { "clear", $"add True 15000 -1 0" }, Calls);

            Calls.Clear();
            WeatherMath.Hourly(memory, vector, 5, parts);                             // the same value: the modifier is left
            Assert.Empty(Calls);

            row[1] = 0;                                                               // half the dot: the value is nothing
            Calls.Clear();
            WeatherMath.Hourly(memory, vector, 5, parts);
            Assert.Equal(0, *(long*)(memory + 0x240));
            Assert.Equal(0, *(long*)(memory + 0x268));
            Assert.Equal(new[] { "clear" }, Calls);

            row[0] = 1000000000; row[1] = 2000000000; row[2] = 3000000000;            // a dot past the clamp
            WeatherMath.Hourly(memory, vector, 5, parts);
            Assert.Equal(100000, *(long*)(memory + 0x240));
            Assert.Equal($"add True 100000 -1 0", Calls[^1]);

            *(long*)(memory + 0x248) = -50;
            WeatherMath.Hourly(memory, vector, 24, parts);                            // the hour 0 of a day: no fraction, a negative phase kept
            Assert.Equal(1, *(int*)(memory + 0x260));
            WeatherMath.Hourly(memory, vector, 23, parts);                            // the last hour's fraction: 230000000000 / 2400000 = 95833
            Assert.Equal((-50 + 95833) * 3 / 12500 + 1, *(int*)(memory + 0x260));
        }
        finally { NativeMemory.Free((void*)memory); NativeMemory.Free((void*)vector); NativeMemory.Free((void*)numbers); }
    }

    /// <summary>
    /// The leaf reads the constant (0x33FBB20) and the multiplier (0x3139EF8) the function's rip-relative reads name,
    /// the log's flag (0x3510D2A), and the modifier's clear (0x5A08D0), the definition's getter (0x59F9E0) and the
    /// modifier's add (0x59FD70), each the call the game makes at +0x1B5, +0x1C4 and +0x1EA.
    /// </summary>
    [Fact]
    public void TheGameNamesTheConstantTheMultiplierTheFlagAndTheModifiersFunctionsWhereTheLeafReadsThem()
    {
        var image = Exe.Value;
        var at = image.FindAll(Performance.Signatures.WeatherHourly)[0];
        Assert.Equal(0xFA8E20, at - image.Base);
        var code = (byte*)at;
        var parts = WeatherMath.Resolve(image, code, (int)(image.Function(at).End - at));
        Assert.Equal(0x33FBB20, (nint)parts.Constant - image.Base);
        Assert.Equal(0x3139EF8, (nint)parts.Multiplier - image.Base);
        Assert.Equal(0x3510D2A, (nint)parts.LogFlag - image.Base);
        nint Call(int offset) => (nint)(code + offset + 5 + *(int*)(code + offset + 1));
        Assert.Equal(Call(0x1B5), (nint)parts.Clear);
        Assert.Equal(0x5A08D0, Call(0x1B5) - image.Base);
        Assert.Equal(Call(0x1C4), (nint)parts.Definition);
        Assert.Equal(0x59F9E0, Call(0x1C4) - image.Base);
        Assert.Equal(Call(0x1EA), (nint)parts.Add);
        Assert.Equal(0x59FD70, Call(0x1EA) - image.Base);
        Assert.Throws<InvalidOperationException>(() => WeatherMath.Resolve(image, code, 0x100));   // before them: the part stays off
    }
}
