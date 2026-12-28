using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The worker lambdas' shares on paper: a long loop takes the larger of its stride and its share, a short one keeps
/// its stride, and a lambda is known by the locked add it takes from its cursor with.
/// </summary>
public unsafe class SupplyBatchTests
{
    [Fact]
    public void ALongLoopTakesTheLargerOfItsStrideAndItsShare()
    {
        Assert.Equal(4, SupplyBatch.Step(100, 4, 128, 6, 64));    // short: the stride
        Assert.Equal(4, SupplyBatch.Step(128, 4, 128, 6, 64));    // a 64th of 128 is 2: still the stride
        Assert.Equal(15, SupplyBatch.Step(1000, 4, 128, 6, 64));  // a 64th of 1000
        Assert.Equal(32, SupplyBatch.Step(10000, 4, 128, 6, 32)); // a 64th of 10000, at most 32
        Assert.Equal(3, SupplyBatch.Step(500, 0, 256, 7, 16));    // a stride that is not positive is one
        Assert.Equal(3, SupplyBatch.Step(500, -3, 256, 7, 16));
        Assert.Equal(4, SupplyBatch.Step(256, 4, 256, 7, 16));    // a 128th of 256 is 2: the stride stays
        Assert.Equal(2, SupplyBatch.Step(64, 1, 64, 5, 8));       // a 32th of 64
        Assert.Equal(8, SupplyBatch.Step(256, 1, 64, 5, 8));      // a 32th of 256, at most 8
        Assert.Equal(20, SupplyBatch.Step(100000, 20, 256, 7, 16)); // the share is never below the stride
    }

    [Fact]
    public void AnArmysMembersAreCappedByTheLengthOfTheLoop()
    {
        Assert.Equal(8, SupplyBatch.ArmyCap(64));
        Assert.Equal(8, SupplyBatch.ArmyCap(511));
        Assert.Equal(16, SupplyBatch.ArmyCap(512));
        Assert.Equal(3, SupplyBatch.Step(100, 1, 64, 5, SupplyBatch.ArmyCap(100)));    // a 32th of 100 under the cap of 8
        Assert.Equal(8, SupplyBatch.Step(400, 1, 64, 5, SupplyBatch.ArmyCap(400)));    // a 32th of 400 is 12: the cap of a loop under 512
        Assert.Equal(16, SupplyBatch.Step(2000, 1, 64, 5, SupplyBatch.ArmyCap(2000))); // a 32th of 2000 is 62: the cap from 512 on
    }

    [Fact]
    public void ALambdaIsKnownByTheLockedAddItTakesFromItsCursorWith()
    {
        byte* code = (byte*)NativeMemory.AllocZeroed(0x60);
        Assert.False(SupplyBatch.TakesCursor((nint)code));
        code[0x10] = 0xF0; code[0x11] = 0x0F; code[0x12] = 0xC1; code[0x13] = 0x07;
        Assert.True(SupplyBatch.TakesCursor((nint)code));        // lock xadd [rdi],eax
        code[0x11] = 0x41; code[0x12] = 0x0F; code[0x13] = 0xC1; code[0x14] = 0x07;
        Assert.True(SupplyBatch.TakesCursor((nint)code));        // lock xadd [rdi],r8d
        code[0x10] = 0xF0; code[0x11] = 0x41; code[0x12] = 0x0B; code[0x13] = 0xC1; // lock xadd is 0F C1: 0B is not it
        Assert.False(SupplyBatch.TakesCursor((nint)code));
        code[0x44] = 0xF0; code[0x45] = 0x0F; code[0x46] = 0xC1; code[0x47] = 0x07;
        Assert.True(SupplyBatch.TakesCursor((nint)code));        // the last four bytes looked at
        code[0x44] = 0x90; code[0x45] = 0x90; code[0x46] = 0x90; code[0x47] = 0x90;
        code[0x45] = 0xF0; code[0x46] = 0x0F; code[0x47] = 0xC1; // one byte further on: not looked at
        Assert.False(SupplyBatch.TakesCursor((nint)code));
        NativeMemory.Free(code);
    }
}
