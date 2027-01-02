using System.Numerics;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A unit's strength cap on paper: what the game's own instructions give for the cap and for a handle's resolution
/// over random handles, tables, caps and ratios; and the places the cap reads are those of the installed game.
/// </summary>
public unsafe class UnitStrCapTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private const ulong Hash = 0x49631A45;

    /// <summary>
    /// The game's cap, as its instructions have it: the greater of the unit's own cap and 100 times the ratio, the
    /// product wrapping as 64 bits, the share taken through the magic constant 29F16B11C6D1E109h with its correction.
    /// </summary>
    private static long Model(long own, long ratio)
    {
        var basis = 100L;
        if (own > basis) basis = own;
        var product = unchecked(basis * ratio);
        var shifted = ((BigInteger)product * unchecked((long)0x29F16B11C6D1E109UL)) >> 64 >> 14; // imul rax; sar rdx,14h
        var share = (long)shifted + (shifted.Sign < 0 ? 1 : 0);                                  // shr rax,3Fh; add rdx,rax
        return share < 0 ? 0 : share > basis ? basis : share;
    }

    /// <summary>The game's lookup, as its instructions have it: the walk starts a byte from the ideal entry and goes on while the entry's probe byte is not below it.</summary>
    private static nint Model(byte* manager, uint first, uint second)
    {
        if ((nint)manager == 0) return 0;
        var buckets = *(byte**)(manager + 8);
        var mask = *(int*)(manager + 0x14);
        var product = (((ulong)first << 32) + second) * Hash;
        var index = ((long)(int)(uint)(product >> 32) ^ (long)(int)(uint)product) & mask;
        var entry = buckets + index * 24;
        byte distance = 1;
        while (distance <= entry[4])
        {
            if (*(uint*)(entry + 0x0C) == second && *(uint*)(entry + 8) == first) return *(nint*)(entry + 0x10);
            entry += 24;
            distance++;
        }
        return 0;
    }

    [Fact]
    public void WhatTheGameFindsAndCapsIsFoundAndCapped()
    {
        var random = new Random(7);
        var high = (nint*)NativeMemory.AllocZeroed(8);
        var middle = (nint*)NativeMemory.AllocZeroed(8);
        var low = (nint*)NativeMemory.AllocZeroed(8 * 0x64);
        var manager = (byte*)NativeMemory.AllocZeroed(0x20);
        var buckets = (byte*)NativeMemory.AllocZeroed(24 * 17);
        uint handle = 0, second = 0;
        try
        {
            *(nint*)(manager + 8) = (nint)buckets;
            *(int*)(manager + 0x14) = 15;
            for (var round = 0; round < 300; round++)
            {
                // A table of 16 entries with random probe bytes, keys and objects, and a sentinel entry that ends every walk.
                for (var e = 0; e < 16; e++)
                {
                    var entry = buckets + e * 24;
                    entry[4] = (byte)random.Next(0, 40);
                    *(uint*)(entry + 8) = (uint)random.Next(0, 1 << 30);
                    *(uint*)(entry + 0x0C) = (uint)random.Next(0, 1 << 30);
                    *(nint*)(entry + 0x10) = (nint)random.Next(0, 2) * (0x1000 + random.Next(0, 1000));
                }
                buckets[16 * 24 + 4] = 0;
                // The managers' slots are the manager or nothing, each on its own.
                *high = random.Next(0, 2) * (nint)manager;
                *middle = random.Next(0, 2) * (nint)manager;
                for (var l = 0; l < 0x64; l++) low[l] = random.Next(0, 2) * (nint)manager;
                for (var k = 0; k < 2000; k++)
                {
                    handle = (uint)(random.Next(0, 4) switch { 0 => random.Next(0, 0x64), 1 => random.Next(0x64, 0x1269), _ => random.Next(0, 1 << 30) });
                    second = (uint)random.Next(0, 1 << 30);
                    var named = handle > 0x1268 ? *high : handle < 0x64 ? low[handle] : *middle;
                    Assert.Equal(Model((byte*)named, handle, second), UnitStrCap.Resolve(&handle, (nint)high, (nint)middle, (nint)low, Hash));
                }
                for (var k = 0; k < 2000; k++)
                {
                    long own = random.Next(0, 5) switch { 0 => long.MinValue, 1 => random.Next(-200, 200), 2 => random.Next(0, 1 << 20), 3 => random.NextInt64(0, 1L << 40) << 20, _ => long.MaxValue };
                    long ratio = random.Next(0, 6) switch { 0 => long.MinValue, 1 => -random.Next(0, 100000), 2 => random.Next(0, 100001), 3 => 0xFFFFFFFFL, 4 => random.NextInt64(0, 1L << 30) << 20, _ => long.MaxValue };
                    Assert.Equal(Model(own, ratio), UnitStrCap.Capped(own, ratio));
                }
            }
        }
        finally
        {
            NativeMemory.Free(high); NativeMemory.Free(middle); NativeMemory.Free(low);
            NativeMemory.Free(manager); NativeMemory.Free(buckets);
        }
    }

    [Fact]
    public void TheUsualCapsAreAsPlainArithmeticHasThem()
    {
        Assert.Equal(100, UnitStrCap.Capped(0, 100000));     // no cap of its own: 100, at full ratio
        Assert.Equal(100, UnitStrCap.Capped(100, 100000));
        Assert.Equal(100, UnitStrCap.Capped(100, 200000));  // a ratio over 100000 is kept to the cap
        Assert.Equal(500, UnitStrCap.Capped(1000, 50000));
        Assert.Equal(998, UnitStrCap.Capped(999, 99999));   // 99899001 / 100000, cut toward zero
        Assert.Equal(0, UnitStrCap.Capped(1000, -5));       // a share cut toward zero to nothing
        Assert.Equal(0, UnitStrCap.Capped(1000, -50000));   // a negative share is 0
        Assert.Equal(0, UnitStrCap.Capped(1000, 1));        // 1000 / 100000
        Assert.Equal(92233720368547, UnitStrCap.Capped(92233720368547, 100000)); // the greatest product before the wrap
    }

    [Fact]
    public void ThePlacesAreWhereTheInstalledGameHasThem()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.UnitStrCap)[0];
        var l = UnitStrCap.Read(at);
        Assert.Equal(at, image.Function(at).Begin);
        Assert.Equal(image.Base + 0x35105B0, l.High);
        Assert.Equal(image.Base + 0x35105B8, l.Middle);
        Assert.Equal(image.Base + 0x35105C0, l.Low);
        Assert.True(image.InData(l.High, 8));
        Assert.True(image.InData(l.Middle, 8));
        Assert.True(image.InData(l.Low, 8 * 0x64));
        Assert.Equal(0x49631A45UL, l.Hash);
        Assert.Equal(image.Base + 0xFFBE00, l.Ratio);
        Assert.True(image.InCode(l.Ratio, 0x57));
        Assert.Equal(image.Base + 0x228E830, at + 0x1B + 5 + *(int*)(at + 0x1B + 1)); // the resolution
    }
}
