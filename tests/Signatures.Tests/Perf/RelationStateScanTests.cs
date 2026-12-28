using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The scan for a relation state on paper: every other country's relation by its tag's index, the state 2 anywhere, the asked country skipped.</summary>
public class RelationStateScanTests
{
    [Fact]
    public unsafe void AnyOtherCountrysWithTheStateAreFoundAndTheAskedOneIsSkipped()
    {
        fixed (byte* memory = new byte[0x1400])
        {
            // Four countries of 16 bytes (the tag at +8), their pointers in an array object, the tag table (raw tag -> index), and the asked country's diplomacy.
            byte* asked = memory + 0x10;
            byte* second = memory + 0x20;
            byte* third = memory + 0x30;
            byte* fourth = memory + 0x40;
            *(uint*)(asked + 8) = 3;
            *(uint*)(second + 8) = 5;
            *(uint*)(third + 8) = 9;
            *(uint*)(fourth + 8) = 7;
            var countries = (byte**)(memory + 0x80);
            countries[0] = asked; countries[1] = second; countries[2] = third; countries[3] = fourth;
            var array = memory + 0xC0;
            *(nint*)array = (nint)countries;
            *(int*)(array + 0x0C) = 4;
            var indices = (int*)(memory + 0x100);
            indices[3] = 0; indices[5] = 1; indices[7] = 2; indices[9] = 2; // the tag 0 is always the index 0, so no country of the tag 0 is in this test
            var relations = (byte**)(memory + 0x140); // three relations
            var relation = memory + 0x160;
            relations[1] = relation; // the second country's relation, no state yet
            var diplomacy = memory + 0x200; // its +0x788 stays inside the buffer
            *(nint*)(diplomacy + 0x788) = (nint)relations;
            *(nint*)(asked + 0x11F8) = (nint)diplomacy;
            *(nint*)(second + 0x11F8) = (nint)diplomacy;

            Assert.Equal(0, RelationStateScan.Any(asked, (nint)array, (nint)indices));
            relation[8] = 2;
            Assert.Equal(1, RelationStateScan.Any(asked, (nint)array, (nint)indices));
            relation[8] = 1;
            Assert.Equal(0, RelationStateScan.Any(asked, (nint)array, (nint)indices));
            // The asked country's own relation (index 0) in the state does not count: it is skipped before its tag is read.
            relations[0] = memory + 0x170;
            relations[0][8] = 2;
            Assert.Equal(0, RelationStateScan.Any(asked, (nint)array, (nint)indices));
            Assert.Equal(1, RelationStateScan.Any(second, (nint)array, (nint)indices)); // asked about the second: the first's relation 2 counts
            *(int*)(array + 0x0C) = 0;
            Assert.Equal(0, RelationStateScan.Any(second, (nint)array, (nint)indices));
        }
    }
}
