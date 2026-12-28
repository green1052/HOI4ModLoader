using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>A supply list made longer on paper: the added entries take the fill value, a shorter list only its size, and a list beyond its room is left to the game.</summary>
public unsafe class SupplyArrayTests
{
    [Fact]
    public void AddedEntriesTakeTheFillAndAShorterListOnlyTakesItsSize()
    {
        var data = (int*)NativeMemory.Alloc(0x100);
        for (var i = 0; i < 0x40; i++) data[i] = -1;
        var list = (byte*)NativeMemory.AllocZeroed(0x18);
        *(nint*)list = (nint)data;
        *(int*)(list + 8) = 8;
        *(int*)(list + 0x0C) = 2;
        int fill = 0x12345678;
        long wide = unchecked((long)0xFFFFFFFF << 32 | 0x76543210); // the game reads the value's low 4 bytes
        Assert.True(SupplyArray.Grown(list, 5, (int*)&wide));
        Assert.Equal(-1, data[0]);
        Assert.Equal(unchecked((int)0x76543210), data[2]);
        Assert.Equal(unchecked((int)0x76543210), data[4]);
        Assert.Equal(-1, data[5]);
        Assert.Equal(5, *(int*)(list + 0x0C));
        Assert.True(SupplyArray.Grown(list, 3, &fill));
        Assert.Equal(3, *(int*)(list + 0x0C));
        Assert.Equal(unchecked((int)0x76543210), data[3]); // not touched by making it shorter
        fill = 0;
        Assert.True(SupplyArray.Grown(list, 8, &fill));
        Assert.Equal(0, data[3]);
        Assert.Equal(0, data[7]);
        Assert.Equal(-1, data[8]);
        Assert.True(SupplyArray.Grown(list, 0, &fill));
        Assert.Equal(0, *(int*)(list + 0x0C));
        Assert.False(SupplyArray.Grown(list, 9, &fill)); // beyond the room: the game grows the list
        Assert.Equal(0, *(int*)(list + 0x0C));
    }

    [Fact]
    public void TheResizingIsFoundAtItsBeginningInTheInstalledGame()
    {
        var game = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        Assert.Equal(0x204FC0, game.Function(game.FindAll(Performance.Signatures.SupplyArrayResize, 1)[0]).Begin - game.Base);
    }
}
