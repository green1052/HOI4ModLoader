using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The scripted diplomacy's empty answers on paper, and the three virtual slots as the installed game has them.
/// </summary>
public unsafe class ScriptedDiploTests
{
    [Fact]
    public void AnEmptyListOrAFreeActionIsAnsweredAtOnceAndNothingElse()
    {
        var definition = (byte*)NativeMemory.AllocZeroed(0x480);
        var action = (byte*)NativeMemory.AllocZeroed(0x80);
        try
        {
            *(nint*)(action + 0x78) = (nint)definition;
            Assert.True(ScriptedDiplo.Empty((nint)action, 0x4C));
            Assert.True(ScriptedDiplo.Empty((nint)action, 0xFC));
            *(int*)(definition + 0x4C) = 1;
            Assert.False(ScriptedDiplo.Empty((nint)action, 0x4C));
            Assert.True(ScriptedDiplo.Empty((nint)action, 0xFC));
            *(int*)(definition + 0x4C) = -1;
            Assert.False(ScriptedDiplo.Empty((nint)action, 0x4C));

            // Free: nothing in the third list, the cost and the power constants not above 0.
            Assert.False(ScriptedDiplo.Free((nint)action)); // the constants' flags are off: the game evaluates them
            definition[0x320 + 9] = 1;
            Assert.False(ScriptedDiplo.Free((nint)action));
            definition[0x3F0 + 9] = 1;
            Assert.True(ScriptedDiplo.Free((nint)action));
            *(long*)(definition + 0x3F0 + 0x40) = 1;
            Assert.False(ScriptedDiplo.Free((nint)action));
            *(long*)(definition + 0x3F0 + 0x40) = -5;
            Assert.True(ScriptedDiplo.Free((nint)action));
            *(long*)(definition + 0x320 + 0x40) = 1;
            Assert.False(ScriptedDiplo.Free((nint)action));
            *(long*)(definition + 0x320 + 0x40) = long.MinValue;
            Assert.True(ScriptedDiplo.Free((nint)action));
            *(int*)(definition + 0xA4) = 1;
            Assert.False(ScriptedDiplo.Free((nint)action));
        }
        finally
        {
            NativeMemory.Free(definition);
            NativeMemory.Free(action);
        }
    }

    [Fact]
    public void TheSlotsAreWhereTheInstalledGameHasThem()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var vtable = image.VTable(Performance.Signatures.ScriptedDiploAction);
        Assert.Equal(image.Base + 0x29CC3B8, vtable);
        var (available, shown, affordable) = ScriptedDiplo.Read(image, vtable);
        Assert.Equal(image.Base + 0xB09A50, available);
        Assert.Equal(image.Base + 0xB08A70, shown);
        Assert.Equal(image.Base + 0xB08E90, affordable);
        // Each answers 1 for the empty case: mov bl,1.
        foreach (var at in new[] { available + 0x78, shown + 0x3C9, affordable + 0x11C })
            Assert.Equal("B301", Convert.ToHexString(new ReadOnlySpan<byte>((void*)at, 2)));
    }
}
