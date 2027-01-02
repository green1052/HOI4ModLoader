using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The burning's toggle on paper: what the game's own loop leaves in the items and the flag byte, and the functions
/// it asks, over random objects, with the three functions replaced by ones that note their calls; and the places
/// the toggle reads in the installed game.
/// </summary>
public unsafe class BurningToggleTests
{
    private static readonly List<string> Calls = [];
    private static byte* _flags;

    [UnmanagedCallersOnly] private static void SetOn(nint item)
    {
        lock (Calls) Calls.Add($"on {item}");
    }

    // The animation changes the flag byte on the way, as a game function may: the toggle reads the byte again after its loop.
    [UnmanagedCallersOnly] private static void Animate(nint mesh, byte* state, uint zero)
    {
        lock (Calls) Calls.Add($"animate {mesh} {(nint)state} {zero}");
        *_flags ^= 2;
    }

    [UnmanagedCallersOnly] private static void Reset(nint mesh, uint zero)
    {
        lock (Calls) Calls.Add($"reset {mesh} {zero}");
    }

    /// <summary>The game's toggle, as its instructions have it.</summary>
    private static void Model(byte* self, byte enable, nint idle, Action<nint> setOn, Action<nint, nint, uint> animate, Action<nint, uint> reset)
    {
        var items = (nint*)(*(nint*)(self + 0x1530));
        var end = items + *(int*)(self + 0x153C);
        if (enable != 0)
        {
            for (var cur = items; cur != end; cur++) setOn(*cur);
            self[0x1761] |= 0x0C;
            return;
        }
        var flags = self[0x1761];
        if ((flags & 4) != 0 || (flags & 8) == 0)
        {
            for (var cur = items; cur != end; cur++)
            {
                var item = (byte*)*cur;
                *(int*)(item + 0x0C) = 0;
                var mesh = *(nint*)item;
                if (mesh == 0) continue;
                animate(mesh, idle, 0);
                reset(*(nint*)item, 0);
            }
            flags = self[0x1761];
        }
        self[0x1761] = (byte)((flags & 0xFB) | 8);
    }

    [Fact]
    public void WhatTheGameLeavesIsLeftAndAsked()
    {
        var random = new Random(37);
        var self = (byte*)NativeMemory.AllocZeroed(0x1768);
        var copy = (byte*)NativeMemory.AllocZeroed(0x1768);
        var idle = (byte*)NativeMemory.Alloc(8);
        var list = (nint*)NativeMemory.AllocZeroed(8 * 12);
        var items = (byte*)NativeMemory.AllocZeroed(0x10 * 12);   // the item objects: a mesh at +0 (or nothing), a count at +0xC
        var itemsCopy = (byte*)NativeMemory.AllocZeroed(0x10 * 12);
        var meshes = new byte*[4];
        for (var k = 0; k < meshes.Length; k++) meshes[k] = (byte*)NativeMemory.AllocZeroed(0x20);
        try
        {
            idle[0] = (byte)'i'; idle[1] = (byte)'d'; idle[2] = (byte)'l'; idle[3] = (byte)'e'; idle[4] = 0;
            _flags = self + 0x1761;
            *(nint*)(self + 0x1530) = (nint)list;
            *(nint*)(copy + 0x1530) = (nint)list;
            for (var k = 0; k < 12; k++) list[k] = (nint)(items + 0x10 * k);
            for (var round = 0; round < 2000; round++)
            {
                *(int*)(self + 0x153C) = random.Next(0, 13);
                for (var k = 0; k < 12; k++)
                {
                    *(nint*)(items + 0x10 * k) = random.Next(0, 3) == 0 ? 0 : (nint)meshes[random.Next(0, meshes.Length)];
                    *(int*)(items + 0x10 * k + 0x0C) = random.Next(0, 100);
                }
                self[0x1761] = (byte)random.Next(0, 256);
                var enable = (byte)random.Next(0, 2);
                Buffer.MemoryCopy(self, copy, 0x1768, 0x1768);
                *(nint*)(copy + 0x1530) = (nint)list;
                Buffer.MemoryCopy(items, itemsCopy, 0x10 * 12, 0x10 * 12);
                Calls.Clear();
                Model(copy, enable, (nint)idle, i => Calls.Add($"on {i}"), (m, s, z) => { Calls.Add($"animate {m} {s} {z}"); copy[0x1761] ^= 2; }, (m, z) => Calls.Add($"reset {m} {z}"));
                var expected = Calls.ToArray();
                var expectedFlags = copy[0x1761];
                var expectedCounts = Enumerable.Range(0, 12).Select(k => *(int*)(items + 0x10 * k + 0x0C)).ToArray();
                // The same object and items as the model began with.
                Buffer.MemoryCopy(itemsCopy, items, 0x10 * 12, 0x10 * 12);
                Calls.Clear();
                BurningToggle.Toggle(self, enable, (nint)idle, (delegate* unmanaged<nint, void>)&SetOn, (delegate* unmanaged<nint, byte*, uint, void>)&Animate, (delegate* unmanaged<nint, uint, void>)&Reset);
                Assert.Equal(expected, Calls.ToArray());
                Assert.Equal(expectedFlags, self[0x1761]);
                Assert.Equal(expectedCounts, Enumerable.Range(0, 12).Select(k => *(int*)(items + 0x10 * k + 0x0C)).ToArray());
            }
        }
        finally
        {
            NativeMemory.Free(self); NativeMemory.Free(copy); NativeMemory.Free(idle); NativeMemory.Free(list); NativeMemory.Free(items); NativeMemory.Free(itemsCopy);
            foreach (var mesh in meshes) NativeMemory.Free(mesh);
        }
    }

    [Fact]
    public void ThePlacesAreWhereTheInstalledGameHasThem()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = image.FindAll(Performance.Signatures.BurningToggle)[0];
        var l = BurningToggle.Read(at);
        Assert.Equal(at, image.Function(at).Begin);
        Assert.Equal(image.Base + 0x16FCEC0, l.SetOn);
        Assert.Equal(image.Base + 0x16FC100, at + 0x7B + 5 + *(int*)(at + 0x7B + 1)); // the clearing, done here
        Assert.Equal(image.Base + 0x29F266C, l.Idle);
        Assert.Equal("idle\0", Encoding.ASCII.GetString(new ReadOnlySpan<byte>((void*)l.Idle, 5)));
        Assert.Equal(image.Base + 0x2308620, l.Animate);
        Assert.Equal(image.Base + 0x2307E80, l.Reset);
        Assert.True(image.InCode(l.SetOn, 1));
        Assert.True(image.InCode(l.Animate, 1));
        Assert.True(image.InCode(l.Reset, 1));
        Assert.True(image.InData(l.Idle, 5));
    }
}
