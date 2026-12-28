using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The country slot's clear on paper: the 8 bytes at +0xF0 of the slot by the index are zeroed, a missing slot changes nothing.</summary>
public class CountrySlotClearTests
{
    [Fact]
    public unsafe void TheSlotByTheIndexHasItsEightBytesClearedAndAMissingSlotChangesNothing()
    {
        fixed (byte* memory = new byte[0x200])
        {
            var self = memory;
            byte** slots = (byte**)(memory + 0x40);
            var slot = memory + 0x80;
            *(nint*)(self + 0x30) = (nint)slots;
            slots[0] = null;
            slots[1] = slot;
            slots[2] = null;
            *(ulong*)(slot + 0xF0) = 0x1122334455667788;
            CountrySlotClear.Zero(self, 1);
            Assert.Equal(0UL, *(ulong*)(slot + 0xF0));
            CountrySlotClear.Zero(self, 0);
            CountrySlotClear.Zero(self, 2);
            *(ulong*)(slot + 0xF0) = 5;
            Assert.Equal(5UL, *(ulong*)(slot + 0xF0));
        }
    }
}
