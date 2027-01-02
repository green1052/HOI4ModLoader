using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The supply system's reset on paper: the flagged bytes are swept until their count is down, and both resets and the functions they call are where the code says.</summary>
public unsafe class SupplyResetTests
{
    [Fact]
    public void TheFlaggedBytesAreSweptUntilTheCountIsDown()
    {
        // Five records of 12 bytes; the first, third and fifth begin with 1.
        var records = (byte*)NativeMemory.AllocZeroed(5 * 12);
        records[0] = 1;
        records[24] = 1;
        records[48] = 1;
        records[5] = 7;
        int count = 3;
        SupplyReset.Sweep(records, 12, &count);
        Assert.Equal(0, count);
        Assert.Equal(0, records[0]);
        Assert.Equal(0, records[24]);
        Assert.Equal(0, records[48]);
        Assert.Equal(7, records[5]);                                                             // only the first byte of a record is the flag

        // Records of 24 bytes with their flag at +4: three are set, but the count says two, so the third stays.
        var five = (byte*)NativeMemory.AllocZeroed(5 * 24);
        five[4] = 1;
        five[24 + 4] = 1;
        five[2 * 24 + 4] = 1;
        count = 2;
        SupplyReset.Sweep(five + 4, 24, &count);
        Assert.Equal(0, count);
        Assert.Equal(0, five[4]);
        Assert.Equal(0, five[28]);
        Assert.Equal(1, five[52]);                                                                // beyond the count
        count = 0;
        five[100] = 9;
        SupplyReset.Sweep(five + 4, 24, &count);                                                 // nothing to sweep: nothing touched
        Assert.Equal(9, five[100]);
    }

    [Fact]
    public void TheResetsAndTheirFunctionsAreWhereTheCodeSaysInTheInstalledGame()
    {
        var game = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var sparse = game.FindAll(Performance.Signatures.SupplyResetSparse, 1)[0];
        Assert.Equal(0x1584050, sparse - game.Base);
        var (state, clear, resize, first, second) = SupplyReset.SparseParts(sparse);
        Assert.Equal(0x33EE030, state - game.Base);
        Assert.Equal(0xF4C570, clear - game.Base);
        Assert.Equal(0x204FC0, resize - game.Base);
        Assert.Equal(0x2D4, first);
        Assert.Equal(0x2EC, second);
        var work = game.Function(game.FindAll(Performance.Signatures.SupplyResetWork, 1)[0]).Begin;
        Assert.Equal(0x12B4850, work - game.Base);
        var (workClear, rangeClear) = SupplyReset.WorkParts(work);
        Assert.Equal(0xF4C5A0, workClear - game.Base);
        Assert.Equal(0xA44CD0, rangeClear - game.Base);
    }
}
