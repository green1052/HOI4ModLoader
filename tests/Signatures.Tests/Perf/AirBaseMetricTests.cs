using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>An air base widget's metric on paper: when it is nothing, and what the owner's virtual gives; the two flag leaves and the multiplier of the game's code.</summary>
public unsafe class AirBaseMetricTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    /// <summary>The owner's virtual on paper: the long at +0x100 of the owner goes to the out.</summary>
    [UnmanagedCallersOnly] private static nint Get(nint owner, nint result)
    {
        *(long*)result = *(long*)(owner + 0x100);
        return result;
    }

    [Fact]
    public void TheMetricIsTheOwnersValueOnceTheObjectItsBitAndTheTwoFlagsAllowIt()
    {
        var memory = (nint)NativeMemory.AllocZeroed(0x1000);
        try
        {
            var vtable = memory;
            ((nint*)vtable)[0x1B0 / 8] = (nint)(delegate* unmanaged<nint, nint, nint>)&Get;
            var owner = memory + 0x400; *(nint*)owner = vtable; *(long*)(owner + 0x100) = 60000;
            var self = owner + 0x10;                                            // the widget, the owner's virtual asked with the owner
            var p = memory + 0x600; var sub = memory + 0x700;
            *(nint*)(self + 0x1E0) = p; *(nint*)(p + 0xB8) = sub; *(byte*)(sub + 0xD2) = 1;
            long value = -1, scaled = -1, multiplier = 150000;
            Assert.Equal((nint)(&value), AirBaseMetric.Metric(self, (nint)(&value), (nint)(&scaled), &multiplier));
            Assert.Equal(60000, value);
            Assert.Equal(90000, scaled);                                        // 60000 * 150000 / 100000
            Assert.Equal(1, *(int*)(self + 0x70));
            Assert.Equal(60000, *(long*)(self + 0x78));

            // Each of the four conditions keeps the metric at nothing, the scaled value untouched.
            scaled = -1; value = 1;
            *(byte*)(self + 0x23C) = 1;                                         // the first flag (the leaf of +0x24C)
            Assert.Equal((nint)(&value), AirBaseMetric.Metric(self, (nint)(&value), (nint)(&scaled), &multiplier));
            Assert.Equal(0, value);
            Assert.Equal(-1, scaled);
            *(byte*)(self + 0x23C) = 0; *(byte*)(self + 0x23D) = 1;             // the second (the leaf of +0x24D)
            Assert.Equal(0, *(long*)AirBaseMetric.Metric(self, (nint)(&value), (nint)(&scaled), &multiplier));
            *(byte*)(self + 0x23D) = 0; *(byte*)(sub + 0xD2) = 2;               // the bit is not the lowest one
            Assert.Equal(0, *(long*)AirBaseMetric.Metric(self, (nint)(&value), (nint)(&scaled), &multiplier));
            *(byte*)(sub + 0xD2) = 1; *(nint*)(self + 0x1E0) = 0;               // no object
            Assert.Equal(0, *(long*)AirBaseMetric.Metric(self, (nint)(&value), (nint)(&scaled), &multiplier));
            Assert.Equal(-1, scaled);
        }
        finally { NativeMemory.Free((void*)memory); }
    }

    /// <summary>
    /// The game asks its two flags through the calls at +0x46 and +0x53, two leaves reading the bytes at +0x24C and
    /// +0x24D of the widget less 0x10, asks the owner's virtual at +0x1B0 of its vtable, and multiplies by the slot
    /// its imul rdx,[rip+disp32] at +0x81 names.
    /// </summary>
    [Fact]
    public void TheGameReadsItsFlagsThroughTwoLeavesAndMultipliesByTheSlot()
    {
        var image = Exe.Value;
        var at = image.FindAll(Performance.Signatures.AirBaseMetric)[0];
        Assert.Equal(0xCD5960, at - image.Base);
        var code = (byte*)at;
        AirBaseMetric.Flags(image, code);
        nint Call(int offset) => (nint)(code + offset + 5 + *(int*)(code + offset + 1));
        Assert.Equal(0x24C, *(int*)(Call(0x46) + 3));                                // movzx eax,byte ptr [rcx+24Ch]
        Assert.Equal(0x24D, *(int*)(Call(0x53) + 3));                                 // movzx eax,byte ptr [rcx+24Dh]
        Assert.Equal(0x1B0, *(int*)(code + 0x6B));                                           // call qword ptr [rax+1B0h]
        Assert.Equal(0x33F2F58, (nint)AirBaseMetric.Multiplier(image, code) - image.Base);
        Assert.Throws<InvalidOperationException>(() => AirBaseMetric.Flags(image, code + 0x60));      // past the calls: a byte that is no call to a leaf: the part stays off
    }
}
