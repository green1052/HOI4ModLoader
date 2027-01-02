using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The supply routes' least values on paper: what the game's own instructions leave in the nodes over random routes
/// and nodes, and the sentinel the installed game compares with.
/// </summary>
public unsafe class SupRouteMinValsTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    /// <summary>The game's loop, as its instructions have it: the sentinel stored into a local by the call, then compared.</summary>
    private static void Model(byte* self, long sentinel)
    {
        var sub = *(byte**)(self + 0x80);
        var entries = *(byte**)(sub + 0x218);
        var count = *(int*)(sub + 0x224);
        for (var i = 0; i < count; i++)
        {
            var entry = entries + 24 * i;
            var node = *(byte**)(entry + 8);
            var value = *(long*)(entry + 0x10);
            node[0x1E] = 1;
            var current = *(long*)(node + 0x38);
            if (current == sentinel || !(current <= value)) *(long*)(node + 0x38) = value;
        }
    }

    [Fact]
    public void WhatTheGameLeavesInTheNodesIsLeftThere()
    {
        var random = new Random(19);
        byte*[] nodes = new byte*[8], modelNodes = new byte*[8];
        for (var k = 0; k < 8; k++)
        {
            nodes[k] = (byte*)NativeMemory.AllocZeroed(0x40);
            modelNodes[k] = (byte*)NativeMemory.AllocZeroed(0x40);
        }
        var self = (byte*)NativeMemory.AllocZeroed(0x88);
        var sub = (byte*)NativeMemory.AllocZeroed(0x228);
        var modelSelf = (byte*)NativeMemory.AllocZeroed(0x88);
        var modelSub = (byte*)NativeMemory.AllocZeroed(0x228);
        var routes = (byte*)NativeMemory.AllocZeroed(24 * 16);
        var modelRoutes = (byte*)NativeMemory.AllocZeroed(24 * 16);
        try
        {
            *(nint*)(self + 0x80) = (nint)sub;
            *(nint*)(sub + 0x218) = (nint)routes;
            *(nint*)(modelSelf + 0x80) = (nint)modelSub;
            *(nint*)(modelSub + 0x218) = (nint)modelRoutes;
            for (var round = 0; round < 2000; round++)
            {
                var count = random.Next(0, 17);
                *(int*)(sub + 0x224) = count;
                *(int*)(modelSub + 0x224) = count;
                for (var k = 0; k < 8; k++)
                {
                    // A node's value: the sentinel, near it, or anything at all; its touched byte as it was.
                    *(long*)(nodes[k] + 0x38) = random.Next(0, 4) switch { 0 => -100000L, 1 => random.Next(-100005, -99995), 2 => random.NextInt64(-1000, 100000), _ => random.NextInt64(long.MinValue, long.MaxValue) };
                    nodes[k][0x1E] = (byte)random.Next(0, 2);
                    Buffer.MemoryCopy(nodes[k], modelNodes[k], 0x40, 0x40);
                }
                for (var r = 0; r < count; r++)
                {
                    var k = random.Next(0, 8);
                    *(nint*)(routes + 24 * r + 8) = (nint)nodes[k];
                    *(nint*)(modelRoutes + 24 * r + 8) = (nint)modelNodes[k];
                    var value = random.Next(0, 3) switch { 0 => -100000L, 1 => random.Next(-1000, 100000), _ => random.NextInt64(long.MinValue, long.MaxValue) };
                    *(long*)(routes + 24 * r + 0x10) = value;
                    *(long*)(modelRoutes + 24 * r + 0x10) = value;
                }
                SupRouteMinVals.Minimums((nint)self, -100000L);
                Model(modelSelf, -100000L);
                for (var k = 0; k < 8; k++) Assert.Equal(new ReadOnlySpan<byte>(modelNodes[k], 0x40).ToArray(), new ReadOnlySpan<byte>(nodes[k], 0x40).ToArray());
            }
        }
        finally
        {
            for (var k = 0; k < 8; k++) NativeMemory.Free(nodes[k]);
            for (var k = 0; k < 8; k++) NativeMemory.Free(modelNodes[k]);
            NativeMemory.Free(self); NativeMemory.Free(sub); NativeMemory.Free(modelSelf); NativeMemory.Free(modelSub);
            NativeMemory.Free(routes); NativeMemory.Free(modelRoutes);
        }
    }

    [Fact]
    public void TheSentinelIsTheNegatedConstantOfTheInstalledGame()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.SupRouteMinVals)[0];
        Assert.Equal(at, image.Function(at).Begin);
        Assert.Equal(-100000L, SupRouteMinVals.Read(at));
        Assert.Equal(image.Base + 0x257F210, at + 0x56 + 5 + *(int*)(at + 0x56 + 1)); // neg rdx; mov rax,rcx; mov [rcx],rdx; ret
        Assert.Equal(100000u, *(uint*)(at + 0x4E));
    }
}
