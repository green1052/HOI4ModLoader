using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;
using Performance;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Signatures.Tests.Perf;

/// <summary>
/// The loading-time caches on paper: how the game's strings and paths are keyed, the records the shader cache keeps,
/// the import it answers, and what the installed exe shows of the two hook points.
/// </summary>
public unsafe partial class StartupCacheTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint LoadLibraryExW(string path, nint file, uint flags);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FreeLibrary(nint module);

    // The shape of CGraphics::GetOrLoadShader: four pointers in registers, three on the stack.
    [Function(CallingConventions.Microsoft)] internal delegate nint SevenFn(nint a, nint b, nint c, nint d, nint e, nint f, nint g);
    // A native function of that shape: a + b + c + d + e + f + g, in machine code.
    private static readonly byte[] SevenSum = [0x48, 0x8B, 0xC1, 0x48, 0x03, 0xC2, 0x49, 0x03, 0xC0, 0x49, 0x03, 0xC1, 0x48, 0x03, 0x44, 0x24, 0x28, 0x48, 0x03, 0x44, 0x24, 0x30, 0x48, 0x03, 0x44, 0x24, 0x38, 0xC3];

    // The shape of OpenTextureFile: two pointers and a byte. a + b + c.
    [Function(CallingConventions.Microsoft)] internal delegate nint ByteFn(nint a, nint b, byte c);
    private static readonly byte[] ByteSum = [0x48, 0x8B, 0xC1, 0x48, 0x03, 0xC2, 0x45, 0x0F, 0xB6, 0xC0, 0x49, 0x03, 0xC0, 0xC3];

    [Fact]
    public void SevenArgumentsPassThroughAHook()
    {
        var code = Kernel.Executable(SevenSum);
        Assert.NotEqual(0, code);
        var call = (delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, nint>)code;
        Assert.Equal((nint)28, call(1, 2, 3, 4, 5, 6, 7));
        // Made as Patches.Hook makes it, without it: its owner is one static for all tests.
        IHook<SevenFn>? hook = null;
        hook = Reloaded.Hooks.ReloadedHooks.Instance.CreateHook<SevenFn>((a, b, c, d, e, f, g) => hook!.OriginalFunction(a, b, c, d, e, f, g) + 1, code);
        hook.Activate();
        Assert.Equal((nint)29, call(1, 2, 3, 4, 5, 6, 7));
        hook.Disable();
        Assert.Equal((nint)28, call(1, 2, 3, 4, 5, 6, 7));
    }

    [Fact]
    public void TwoPointersAndABytePassThroughAHook()
    {
        var code = Kernel.Executable(ByteSum);
        Assert.NotEqual(0, code);
        var call = (delegate* unmanaged<nint, nint, byte, nint>)code;
        Assert.Equal((nint)60, call(10, 20, 30));
        IHook<ByteFn>? hook = null;
        hook = Reloaded.Hooks.ReloadedHooks.Instance.CreateHook<ByteFn>((a, b, c) => hook!.OriginalFunction(a, b, c) + 1, code);
        hook.Activate();
        Assert.Equal((nint)61, call(10, 20, 30));
        hook.Disable();
        Assert.Equal((nint)60, call(10, 20, 30));
    }

    // ---- the game's strings ----

    [Fact]
    public void AGameStringIsReadFromItsInlineTextOrItsPointer()
    {
        var s = default(StartupCaches.GameString);
        fixed (byte* inline = "terrain"u8)
            Buffer.MemoryCopy(inline, &s, 16, 7);
        s.Length = 7;
        s.Capacity = 15;
        Assert.True(StartupCaches.Text(&s, out var text));
        Assert.True(text.SequenceEqual("terrain"u8));

        fixed (byte* heap = "gfx/map/terrain_ice.dds"u8)
        {
            s.Pointer = (nint)heap;
            s.Length = 23;
            s.Capacity = 32;
            Assert.True(StartupCaches.Text(&s, out text));
            Assert.True(text.SequenceEqual("gfx/map/terrain_ice.dds"u8));
        }
        s.Length = 4097;
        Assert.False(StartupCaches.Text(&s, out _)); // too long to be a path or a name
        s.Pointer = 0;
        s.Length = 3;
        s.Capacity = 16;
        Assert.False(StartupCaches.Text(&s, out _)); // points nowhere
        s.Length = 0;
        Assert.True(StartupCaches.Text(&s, out text)); // nothing, pointing nowhere, is nothing
        Assert.True(text.IsEmpty);
    }

    [Fact]
    public void TheHashIsFnv1a() => Assert.Equal(0xaf63dc4c8601ec8cUL, StartupCaches.Fnv(14695981039346656037UL, "a"u8));

    // The keys were computed apart from this code, from the concatenation of what is fed to them.

    [Fact]
    public void AShaderIsKeyedByItsObjectItsNameAndEveryDefine()
    {
        var defines = stackalloc StartupCaches.GameString[2];
        fixed (byte* a = "A"u8, b = "B"u8)
        {
            Assert.Equal(0x12e7f0afdcff50dcUL, StartupCaches.ShaderKey(0x1000, "pdxmap"u8, defines, 0));
            defines[0] = new() { Pointer = (nint)a, Length = 1, Capacity = 16 };
            Assert.Equal(0x1b75d45258843741UL, StartupCaches.ShaderKey(0x1000, "pdxmap"u8, defines, 1));
            defines[1] = new() { Pointer = (nint)b, Length = 1, Capacity = 16 };
            Assert.Equal(0xf62510d1ac6a5039UL, StartupCaches.ShaderKey(0x1000, "pdxmap"u8, defines, 2));
            // The defines the other way round make another shader, and so does another object.
            defines[0] = new() { Pointer = (nint)b, Length = 1, Capacity = 16 };
            defines[1] = new() { Pointer = (nint)a, Length = 1, Capacity = 16 };
            Assert.NotEqual(0xf62510d1ac6a5039UL, StartupCaches.ShaderKey(0x1000, "pdxmap"u8, defines, 2));
            Assert.NotEqual(0x12e7f0afdcff50dcUL, StartupCaches.ShaderKey(0x2000, "pdxmap"u8, defines, 0));
            // A define that cannot be read: there is no key.
            defines[0] = new() { Pointer = 0, Length = 1, Capacity = 16 };
            Assert.Equal(0UL, StartupCaches.ShaderKey(0x1000, "pdxmap"u8, defines, 1));
        }
    }

    [Fact]
    public void ATexturePathIsKnownByItsSlashesAndCaseOnly()
    {
        Span<byte> normalized = stackalloc byte[512];
        Assert.True(StartupCaches.Normalize("GFX\\Map\\Terrain.DDS"u8, normalized, out var length));
        Assert.Equal(19, length);
        Assert.True(normalized[..length].SequenceEqual("gfx/map/terrain.dds"u8));

        Assert.False(StartupCaches.Normalize(""u8, normalized, out _)); // nothing
        Assert.False(StartupCaches.Normalize(Encoding.ASCII.GetBytes(new string('a', 512)), normalized, out _)); // a full table, with no room for its end
        Assert.True(StartupCaches.Normalize(Encoding.ASCII.GetBytes(new string('a', 511)), normalized, out length)); // one short of it
        Assert.Equal(511, length);
        Assert.False(StartupCaches.Normalize("a\tb"u8, normalized, out _)); // a control character
        Assert.False(StartupCaches.Normalize(new byte[] { 0x61, 0x80 }, normalized, out _)); // not ASCII
        Assert.InRange(StartupCaches.ShardOf(0xFEDCBA9876543210UL), 0, 63);
    }

    [Fact]
    public void OpenTextureFileCallsTheStringDestructorWhereItGivesUp()
    {
        var open = Game.Value.FindAll(Performance.Signatures.OpenTextureFile)[0];
        // `mov [r14], r12; mov rcx, rdi; call` at +0x534: its target is 0x2374620 below, the exe's narrower string destructor.
        ReadOnlySpan<byte> giveUp = [0x4D, 0x89, 0x26, 0x48, 0x8B, 0xCF, 0xE8];
        Assert.True(new ReadOnlySpan<byte>((void*)(open + 0x534), 7).SequenceEqual(giveUp));
        Assert.Equal(open - 0x2374620, StartupCaches.DestroyCall(open));
    }

    [Fact]
    public void NoDestructorWithoutTheGiveUpShapeInTheLastPartOfTheCode()
    {
        var code = new byte[0x5E0];
        fixed (byte* at = code)
        {
            Assert.Equal(0, StartupCaches.DestroyCall((nint)at));
            byte[] call = [0x4D, 0x89, 0x26, 0x48, 0x8B, 0xCF, 0xE8, 0x34, 0x12, 0x00, 0x00, 0x49, 0x8B, 0xC6]; // the call is 0x1234 on
            call.CopyTo(code, 0x500);
            Assert.Equal((nint)at + 0x500 + 11 + 0x1234, StartupCaches.DestroyCall((nint)at));
            Array.Clear(code, 0x500, call.Length);
            call.CopyTo(code, 0x47F); // just before the part of the code that is looked at
            Assert.Equal(0, StartupCaches.DestroyCall((nint)at));
            Array.Clear(code, 0x47F, call.Length);
            call[12] = 0x8D; // not `mov rax, r14` after the call: another call
            call.CopyTo(code, 0x500);
            Assert.Equal(0, StartupCaches.DestroyCall((nint)at));
        }
    }

    // ---- the shader disk cache ----

    [Fact]
    public void TheGameImportsD3DCompileFromItsCompiler()
    {
        var mapped = LoadLibraryExW(Path.Combine(InstalledGame.Dir, "hoi4.exe"), 0, 0x22); // as a data file: nothing of it runs
        Assert.NotEqual(0, mapped);
        try
        {
            var image = mapped & ~3;
            // The import thunk of D3DCompile, as the exe's import table lists it.
            Assert.Equal(0x2790040, (int)(ShaderDiskCache.ImportSlot(image, "D3DCOMPILER_47.dll", "D3DCompile") - image));
            Assert.Equal(0x2790040, (int)(ShaderDiskCache.ImportSlot(image, "d3dcompiler_47.dll", "D3DCompile") - image)); // the dll's name is not case-sensitive
            Assert.Equal(0, ShaderDiskCache.ImportSlot(image, "D3DCOMPILER_47.dll", "D3DCompile2")); // the name is
            Assert.Equal(0, ShaderDiskCache.ImportSlot(image, "no-such.dll", "D3DCompile"));
        }
        finally { FreeLibrary(mapped); }
    }

    [Fact]
    public void TheCompilerSaltIsItsLinkTimeAndItsSize()
    {
        if (Cpu.Info.Wine) return; // there the Wine version is mixed in too
        using var pe = new PEReader(File.OpenRead(Process.GetCurrentProcess().MainModule!.FileName!));
        var expected = StartupCaches.Fnv(StartupCaches.FnvBasis, BitConverter.GetBytes(pe.PEHeaders.CoffHeader.TimeDateStamp));
        expected = StartupCaches.Fnv(expected, BitConverter.GetBytes(pe.PEHeaders.PEHeader!.SizeOfImage));
        Assert.Equal(expected, ShaderDiskCache.Salt(NativeLibrary.GetMainProgramHandle()));
    }

    [Fact]
    public void ACompileIsKeyedByEverythingItDependsOn()
    {
        ReadOnlySpan<byte> source = "float4 main() : SV_TARGET { return 1; }"u8;
        fixed (byte* main = "main"u8, ps = "ps_5_0"u8, name = "NAME"u8, one = "1"u8, other = "OTHER"u8)
        {
            var defines = stackalloc long[6]; // three D3D_SHADER_MACROs, each a name and a definition: the third is the end
            defines[0] = (nint)name;
            defines[1] = (nint)one;
            defines[2] = (nint)other;
            Assert.Equal(new ShaderDiskCache.Key(0x8ba1a2052bcec90a, 0x0104bf51a1fa9f45), ShaderDiskCache.KeyOf(0x0123456789ABCDEF, source, main, ps, 1, 0, (nint)defines));
            Assert.Equal(new ShaderDiskCache.Key(0x4d19a44b31ca7297, 0x9ecfd544158c0adb), ShaderDiskCache.KeyOf(0x0123456789ABCDEF, source, main, ps, 1, 0, 0));
            Assert.Equal(new ShaderDiskCache.Key(0xcec575522e1f4587, 0x01916c57f6b19dda), ShaderDiskCache.KeyOf(0, source, null, null, 0, 0, 0));
            Assert.NotEqual(ShaderDiskCache.KeyOf(1, source, main, ps, 1, 0, 0), ShaderDiskCache.KeyOf(1, source, main, ps, 0, 0, 0));
        }
    }

    [Fact]
    public void AMissingStringIsFedAsOneZeroByte()
    {
        ulong a1 = 1, a2 = 2, b1 = 1, b2 = 2;
        ShaderDiskCache.Feed(ref a1, ref a2, (byte*)null);
        ShaderDiskCache.Feed(ref b1, ref b2, [0]);
        Assert.Equal((a1, a2), (b1, b2));
    }

    [Fact]
    public void ARecordCarriesItsKeyItsLengthAndThePayloadsCrc()
    {
        var key = new ShaderDiskCache.Key(0x0123456789ABCDEF, 0xFEDCBA9876543210);
        var record = ShaderDiskCache.Record(key, "123456789"u8);
        Assert.Equal(32 + 9, record.Length);
        Assert.Equal(9, ShaderDiskCache.PayloadLength(record));
        Assert.Equal(key, ShaderDiskCache.KeyIn(record));
        Assert.Equal(0xCBF43926u, BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(28))); // the CRC-32 check value
        Assert.Equal("0123456789abcdef_fedcba9876543210.dxbc", ShaderDiskCache.BlobName(key));

        // Not a record: another magic, a version from another build, a length that is nothing or absurd.
        Assert.Equal(-1, ShaderDiskCache.PayloadLength(record.AsSpan(1)));
        record[4] = 2;
        Assert.Equal(-1, ShaderDiskCache.PayloadLength(record));
        record[4] = 1;
        record[24] = 0;
        Assert.Equal(-1, ShaderDiskCache.PayloadLength(record));
        record[24] = 1;
        record[27] = 1; // one byte over the 16 MB a blob may have
        Assert.Equal(-1, ShaderDiskCache.PayloadLength(record));
        Assert.Equal(-1, ShaderDiskCache.PayloadLength(record.AsSpan(0, 31)));
    }

    [Fact]
    public void APackIsIndexedUpToItsFirstBrokenRecord()
    {
        var first = new ShaderDiskCache.Key(1, 1);
        var second = new ShaderDiskCache.Key(2, 2);
        byte[] whole = [.. ShaderDiskCache.Record(first, "first"u8), .. ShaderDiskCache.Record(second, "second"u8)];
        var index = new Dictionary<ShaderDiskCache.Key, (long Offset, int Bytes, uint Crc)>();
        ShaderDiskCache.PackIndex(whole, index);
        Assert.True(index.Count == 2 && index.ContainsKey(first) && index.ContainsKey(second));
        Assert.Equal(((long)32, 5, ShaderDiskCache.Crc32("first"u8)), index[first]);
        Assert.Equal(((long)32 + 32 + 5, 6, ShaderDiskCache.Crc32("second"u8)), index[second]);

        // A record cut short ends the pack, and so does one that is not a record.
        index.Clear();
        ShaderDiskCache.PackIndex(whole[..(32 + 32 + 3)], index);
        Assert.Equal(first, Assert.Single(index).Key);
        index.Clear();
        ShaderDiskCache.PackIndex([.. whole[..32], .. new byte[40]], index);
        Assert.Equal(((long)32, 5, ShaderDiskCache.Crc32("first"u8)), Assert.Single(index).Value);
    }

    [Fact]
    public void TheMemoryKeepsTheLast512BlobsAnd32MB()
    {
        const ulong tag = 0x5EED_0000_0000_0000; // keys of this test alone
        for (var i = 0; i < 512; i++) ShaderDiskCache.RamInsert(new(tag, (ulong)i + 1), [1]);
        var inUse = new ShaderDiskCache.Key(tag, 1);
        Assert.NotNull(ShaderDiskCache.RamLookup(inUse)); // just used: the last to go
        ShaderDiskCache.RamInsert(new(tag, 0x1000), [2]); // the 513th: the one used longest ago goes
        Assert.Null(ShaderDiskCache.RamLookup(new(tag, 2)));
        Assert.NotNull(ShaderDiskCache.RamLookup(inUse));
        Assert.NotNull(ShaderDiskCache.RamLookup(new(tag, 0x1000)));

        // 32 MB at most: a second 17 MB blob leaves room for none but itself.
        ShaderDiskCache.RamInsert(new(tag, 0x2001), new byte[17 << 20]);
        ShaderDiskCache.RamInsert(new(tag, 0x2002), new byte[17 << 20]);
        Assert.Null(ShaderDiskCache.RamLookup(new(tag, 0x2001)));
        Assert.NotNull(ShaderDiskCache.RamLookup(new(tag, 0x2002)));
        // Too big for the memory: not kept. Kept already: kept as it was.
        ShaderDiskCache.RamInsert(new(tag, 0x2003), new byte[(32 << 20) + 1]);
        Assert.Null(ShaderDiskCache.RamLookup(new(tag, 0x2003)));
        ShaderDiskCache.RamInsert(new(tag, 0x2002), [9]);
        Assert.Equal(17 << 20, ShaderDiskCache.RamLookup(new(tag, 0x2002))!.Length);
    }
}
