using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The supply's greatest node value on paper: every province's key is matched to its node as the game's halving does, and the greatest value wins.</summary>
public unsafe class SupplyMaxValueTests
{
    [Fact]
    public void TheGreatestValueOfTheProvincesNodesIsFoundByTheirKeys()
    {
        // Four (key, node) pairs: keys 5, 7, 9 (no node) and 12; three nodes with values 10, 50 and 70.
        var system = (byte*)NativeMemory.AllocZeroed(0x300);
        var pairs = (int*)NativeMemory.AllocZeroed(8 * 4);
        var nodes = (byte*)NativeMemory.AllocZeroed(3 * 0xE8);
        *(nint*)(system + 0x2C0) = (nint)pairs;
        *(int*)(system + 0x2CC) = 4;
        *(nint*)(system + 0xB8) = (nint)nodes;
        int[] keys = [5, 7, 9, 12], index = [0, 1, -1, 2];
        for (var i = 0; i < 4; i++) { pairs[2 * i] = keys[i]; pairs[2 * i + 1] = index[i]; }
        long[] values = [10, 50, 70];
        for (var i = 0; i < 3; i++) *(long*)(nodes + 0xE8 * i + 0x78) = values[i];

        // Five provinces with the keys 9, 7, 12, 100 (not in the pairs) and 5, behind one another in a list.
        int[] provinceKeys = [9, 7, 12, 100, 5];
        var provinces = (byte*)NativeMemory.AllocZeroed(5 * 0xB0);
        var pointers = (byte**)NativeMemory.AllocZeroed(5 * 8);
        for (var i = 0; i < 5; i++) { pointers[i] = provinces + i * 0xB0; *(int*)(pointers[i] + 0xA4) = provinceKeys[i]; }
        var list = (byte*)NativeMemory.AllocZeroed(0x30);
        *(nint*)(list + 0x18) = (nint)pointers;

        *(int*)(list + 0x24) = 5;
        Assert.Equal(70, SupplyMaxValue.Greatest(system, list)); // the node of key 12; key 9 has none and 100 is not there
        *(int*)(list + 0x24) = 2;
        Assert.Equal(50, SupplyMaxValue.Greatest(system, list)); // only the first two provinces: keys 9 and 7
        *(int*)(list + 0x24) = 1;
        Assert.Equal(0, SupplyMaxValue.Greatest(system, list));  // key 9 alone: no node
        *(int*)(list + 0x24) = 0;
        Assert.Equal(0, SupplyMaxValue.Greatest(system, list));  // no province
        *(int*)(list + 0x24) = 5;
        *(int*)(system + 0x2CC) = 0;
        Assert.Equal(0, SupplyMaxValue.Greatest(system, list));  // no pairs
        *(int*)(system + 0x2CC) = 4;
        *(long*)(nodes + 0x78) = -10;                            // a value below 0 does not become the greatest
        Assert.Equal(70, SupplyMaxValue.Greatest(system, list));
    }
}
