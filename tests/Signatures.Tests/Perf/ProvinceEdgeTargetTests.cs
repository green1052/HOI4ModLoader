using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The province edge's target on paper: the id at +8 of the index's 48-byte edge, handed to the game state's first virtual call.</summary>
public class ProvinceEdgeTargetTests
{
    private static nint _seenSelf;
    private static int _seenId;

    [UnmanagedCallersOnly] private static nint FirstCall(nint self, int id)
    {
        _seenSelf = self;
        _seenId = id;
        return (nint)0x1234;
    }

    [Fact]
    public unsafe void TheEdgesIdGoesThroughTheGameStatesFirstCall()
    {
        fixed (byte* memory = new byte[0x200])
        {
            var vtable = (nint*)(memory + 0x40);
            vtable[0] = (nint)(delegate* unmanaged<nint, int, nint>)&FirstCall;
            var gameState = memory + 0x20;
            *(nint*)gameState = (nint)vtable;
            var province = memory + 0x60;
            var sub = memory + 0x80;
            *(nint*)(province + 0xB8) = (nint)sub;
            var edges = memory + 0x100;
            *(nint*)(sub + 0x70) = (nint)edges;
            for (var i = 0; i < 5; i++) *(int*)(edges + 48 * i + 8) = 100 + i;
            Assert.Equal((nint)0x1234, ProvinceEdgeTarget.Target(province, 3, (nint)gameState));
            Assert.Equal((nint)gameState, _seenSelf);
            Assert.Equal(103, _seenId);
            ProvinceEdgeTarget.Target(province, 0, (nint)gameState);
            Assert.Equal(100, _seenId);
        }
    }
}
