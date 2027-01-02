using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The fronts' flags on paper: what the game's own single-bit instructions give over random fronts, nodes and lists,
/// with the list's allocator replaced by fixed answers; and the growth factor the update reads is data of the
/// installed game.
/// </summary>
public unsafe class FrontFlagsTests
{
    private static readonly List<nint> Allocated = [], Freed = [];

    [UnmanagedCallersOnly] private static nint Allocate(nint allocator, nuint bytes, nuint alignment)
    {
        var block = (nint)NativeMemory.AllocZeroed(bytes);
        lock (Allocated) Allocated.Add(block);
        return block;
    }

    [UnmanagedCallersOnly] private static void Free(nint allocator, nint pointer)
    {
        lock (Freed) Freed.Add(pointer);
    }

    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    /// <summary>The game's update, as its instructions have it: the flags set and cleared one bit at a time, the counts kept in the front's own bytes, the list grown through its allocator.</summary>
    private static void Model(byte* self, float grow)
    {
        *(int*)(self + 0x124) = 0;
        var n = *(int*)(self + 0x94);
        if (n <= 1) return;
        for (uint fi = 1, offset = 0x38; fi < n; fi++, offset += 0x38)
        {
            var front = (byte*)(*(nint*)(self + 0x88)) + offset;
            *(ushort*)(front + 0x30) = 0;
            var data = (uint*)(*(nint*)front);
            var m = *(int*)(front + 0x0C);
            for (var j = 0; j < m; j++)
            {
                var edx = data[j];
                if (((edx >> 27) & 1) == 0) continue;
                var node = (byte*)(*(nint*)(self + 0x70)) + (edx & 0x07FFFFFF) * 0x38;
                var eax = edx;
                edx |= 0x10000000u;
                eax &= ~0x10000000u;
                if (node[0x30] == 0) edx = eax;
                data[j] = edx;
                if (node[0x30] == 0)
                {
                    edx &= ~0x20000000u;
                    data[j] = edx;
                    continue;
                }
                front[0x30]++;
                var ecx = data[j];
                eax = ecx & ~0x20000000u;
                ecx |= 0x20000000u;
                if (node[0x31] == 0) ecx = eax;
                data[j] = ecx;
                if (node[0x31] != 0) front[0x31]++;
            }
            if (front[0x31] == 0) continue;
            var size = *(int*)(self + 0x124);
            var room = *(int*)(self + 0x120);
            if (size != room)
            {
                (*(nint**)(self + 0x118))[size] = (nint)fi;
                (*(int*)(self + 0x124))++;
                continue;
            }
            var grown = Math.Max(size + 1, (int)(room * grow));
            var allocator = *(nint*)(self + 0x128);
            var fresh = (nint*)((delegate* unmanaged<nint, nuint, nuint, nint>)(*(nint*)(*(nint*)allocator + 8)))(allocator, (nuint)(uint)grown * 8, 8);
            fresh[size] = (nint)fi;
            var old = *(nint**)(self + 0x118);
            for (var i = 0; i < size; i++) fresh[i] = old[i];
            *(int*)(self + 0x124) = 0;
            ((delegate* unmanaged<nint, nint, void>)(*(nint*)(*(nint*)allocator + 0x10)))(allocator, (nint)old);
            *(nint**)(self + 0x118) = fresh;
            *(int*)(self + 0x120) = grown;
            *(int*)(self + 0x124) = size + 1;
        }
    }

    /// <summary>A front manager: its fronts (up to six, each with up to twelve provinces), five nodes, and a list with room for four.</summary>
    private struct World
    {
        internal byte* Self, Fronts, Nodes;
        internal nint* List, Vtable, Allocator;

        internal static World Make()
        {
            var w = new World();
            w.Self = (byte*)NativeMemory.AllocZeroed(0x140);
            w.Fronts = (byte*)NativeMemory.AllocZeroed(0x38 * 6);
            w.Nodes = (byte*)NativeMemory.AllocZeroed(0x38 * 5);
            w.List = (nint*)NativeMemory.AllocZeroed(8 * 4);
            w.Vtable = (nint*)NativeMemory.AllocZeroed(8 * 4);
            w.Allocator = (nint*)NativeMemory.AllocZeroed(8);
            *(nint*)(w.Self + 0x88) = (nint)w.Fronts;
            *(nint*)(w.Self + 0x70) = (nint)w.Nodes;
            *(nint*)(w.Self + 0x118) = (nint)w.List;
            *(int*)(w.Self + 0x120) = 4;
            *(nint*)(w.Self + 0x128) = (nint)w.Allocator;
            w.Vtable[1] = (nint)(delegate* unmanaged<nint, nuint, nuint, nint>)&Allocate;
            w.Vtable[2] = (nint)(delegate* unmanaged<nint, nint, void>)&Free;
            *w.Allocator = (nint)w.Vtable;
            return w;
        }

        internal void FreeAll()
        {
            NativeMemory.Free(Self); NativeMemory.Free(Fronts); NativeMemory.Free(Nodes);
            NativeMemory.Free(List); NativeMemory.Free(Vtable); NativeMemory.Free(Allocator);
        }
    }

    [Fact]
    public void WhatTheGameSetsAndKeepsIsSetAndKept()
    {
        var random = new Random(41);
        var provinces = stackalloc uint[12 * 6];
        var modelProvinces = stackalloc uint[12 * 6];
        for (var round = 0; round < 400; round++)
        {
            var w = World.Make();
            var m = World.Make();
            Allocated.Clear();
            Freed.Clear();
            try
            {
                *(int*)(w.Self + 0x94) = random.Next(0, 7);
                for (var f = 0; f < 6; f++)
                {
                    var front = w.Fronts + f * 0x38;
                    var width = random.Next(0, 13);
                    *(nint*)front = (nint)(provinces + 12 * f);
                    *(int*)(front + 0x0C) = width;
                    *(byte*)(front + 0x30) = (byte)random.Next(0, 3);
                    *(byte*)(front + 0x31) = (byte)random.Next(0, 3);
                    for (var p = 0; p < width; p++)
                        provinces[12 * f + p] = random.Next(0, 4) == 0 ? ((uint)random.Next(0, 1 << 30) & ~0x07FFFFFFu) | (uint)random.Next(0, 5) : 0x08000000u | (uint)random.Next(0, 5) | (random.Next(0, 3) == 0 ? 0x30000000u : 0u);
                }
                for (var k = 0; k < 5; k++)
                {
                    w.Nodes[k * 0x38 + 0x30] = (byte)random.Next(0, 2);
                    w.Nodes[k * 0x38 + 0x31] = (byte)random.Next(0, 2);
                }
                for (var i = 0; i < 4; i++) w.List[i] = 0xABC0 + i;
                // The model's world is the same, with its own buffers.
                Buffer.MemoryCopy(w.Self, m.Self, 0x140, 0x140);
                *(nint*)(m.Self + 0x88) = (nint)m.Fronts;
                *(nint*)(m.Self + 0x70) = (nint)m.Nodes;
                *(nint*)(m.Self + 0x118) = (nint)m.List;
                *(nint*)(m.Self + 0x128) = (nint)m.Allocator;
                Buffer.MemoryCopy(w.Fronts, m.Fronts, 0x38 * 6, 0x38 * 6);
                Buffer.MemoryCopy(w.Nodes, m.Nodes, 0x38 * 5, 0x38 * 5);
                for (var f = 0; f < 6; f++) *(nint*)(m.Fronts + f * 0x38) = (nint)(modelProvinces + 12 * f);
                Buffer.MemoryCopy(provinces, modelProvinces, sizeof(uint) * 12 * 6, sizeof(uint) * 12 * 6);
                Buffer.MemoryCopy(w.List, m.List, 8 * 4, 8 * 4);

                FrontFlags.Flags((nint)w.Self, 1.5f);
                Model(m.Self, 1.5f);

                // The manager without the four pointers that differ by construction (the nodes, the fronts, the list's
                // and the allocator's), the fronts, the nodes and the provinces are as the game leaves them.
                foreach (var (from, len) in new[] { (0, 0x70), (0x78, 0x10), (0x90, 0x88), (0x11C, 0xC) })
                    Assert.Equal(new ReadOnlySpan<byte>(m.Self + from, len).ToArray(), new ReadOnlySpan<byte>(w.Self + from, len).ToArray());
                for (var f = 0; f < 6; f++) // each front without its provinces' pointer
                    Assert.Equal(new ReadOnlySpan<byte>(m.Fronts + f * 0x38 + 8, 0x30).ToArray(), new ReadOnlySpan<byte>(w.Fronts + f * 0x38 + 8, 0x30).ToArray());
                Assert.Equal(new ReadOnlySpan<byte>(m.Nodes, 0x38 * 5).ToArray(), new ReadOnlySpan<byte>(w.Nodes, 0x38 * 5).ToArray());
                Assert.Equal(new ReadOnlySpan<uint>(modelProvinces, 12 * 6).ToArray(), new ReadOnlySpan<uint>(provinces, 12 * 6).ToArray());
                var count = *(int*)(w.Self + 0x124);
                var modelList = *(nint**)(m.Self + 0x118);
                var list = *(nint**)(w.Self + 0x118);
                for (var i = 0; i < count; i++) Assert.Equal(modelList[i], list[i]);
                // Every buffer the update took, it gave up again, except the one in use (the model's own included): that is
                // the original one or the last taken.
                Assert.Equal(Allocated.Count, Freed.Count);
                foreach (var block in Allocated.Where(a => a != (nint)list && a != (nint)modelList)) Assert.Contains(block, Freed);
                Assert.True(list == w.List || Allocated.Contains((nint)list));
            }
            finally
            {
                foreach (var block in Allocated) NativeMemory.Free((void*)block);
                w.FreeAll();
                m.FreeAll();
            }
        }
    }

    [Fact]
    public void TheGrowthFactorIsDataOfTheInstalledGame()
    {
        var image = Game.Value;
        var l = FrontFlags.Read(image.FindAll(Performance.Signatures.FrontFlags)[0]);
        Assert.Equal(1.5f, l.Grow);
        Assert.True(image.InData(l.Constant, 4));
    }
}
