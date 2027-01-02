using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The thread's temporary variable map taken, on a made-up context: the flags read, the clear asked when the map holds
/// anything, the map opened for the writes; and the game's function as the installed game has it.
/// </summary>
public unsafe class TempVariableMapTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private static int _cleared;

    [UnmanagedCallersOnly] private static void Clear(nint map) => _cleared++;

    [Fact]
    public void TheMapIsClearedWhenItHoldsAnythingThenOpenedAndTheFlagSet()
    {
        var storage = (nint)NativeMemory.AllocZeroed((nuint)0x2200);
        var buckets = (nint)NativeMemory.AllocZeroed((nuint)(0x30 * 16));
        try
        {
            TempVariableMap.Clear = &Clear;
            var map = storage + 0x30;
            // Taken already: nothing happens.
            *(byte*)(storage + 0x28) = 1;
            Assert.Equal((true, (byte)0), Answer(storage));
            Assert.Equal(0, _cleared);
            *(byte*)(storage + 0x28) = 0;
            // Never made: the game's own function makes it.
            Assert.Equal((false, (byte)0), Answer(storage));
            Assert.Equal(0, _cleared);
            *(byte*)(storage + 0x20E8) = 1;
            // Made and empty: taken without a clear; the map opened for the writes as it is.
            *(nint*)(map + 0x18) = buckets;
            *(int*)(map + 0x24) = 7;
            *(byte*)(map + 0x28) = 3;
            Assert.Equal((true, (byte)1), Answer(storage));
            Assert.Equal((0, (byte)1), (_cleared, *(byte*)(storage + 0x28)));
            Assert.NotNull(VarMap.Temp);
            Assert.Equal((storage + 0x30, buckets, 7, 3), (VarMap.Temp!.Map, VarMap.Temp.Buckets, VarMap.Temp.Mask, VarMap.Temp.MaxPsl));
            // Holding something: cleared first, then opened anew.
            *(byte*)(storage + 0x28) = 0;
            *(int*)(map + 0x20) = 2;
            Assert.Equal((true, (byte)1), Answer(storage));
            Assert.Equal((1, 0), (_cleared, VarMap.Temp!.Count));
            Assert.Equal((byte)1, *(byte*)(storage + 0x28));
        }
        finally
        {
            VarMap.Temp = null;
            NativeMemory.Free((void*)storage);
            NativeMemory.Free((void*)buckets);
        }

        static (bool, byte) Answer(nint storage)
        {
            var ok = TempVariableMap.TryTake(storage, out var taken);
            return (ok, taken);
        }
    }

    [Fact]
    public void TheFunctionIsWhereItsPatternSaysAndShapedAsTheGameHasIt()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.AcquireTempVarMap)[0];
        Assert.Equal(0x5995D0, at - image.Base);
        TempVariableMap.Read(at);
        Assert.Equal(JitLayout.Resolve(image).TlsIndex, TempVariableMap.TlsIndex);
        // The game's own function clears the map through the variable map's clear.
        Assert.Equal(image.FindAll(Performance.Signatures.VarMapClear)[0], at + 0x40 + 5 + *(int*)(at + 0x41));
    }
}
