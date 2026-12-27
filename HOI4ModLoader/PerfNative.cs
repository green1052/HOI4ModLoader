using System.Runtime.InteropServices;

namespace HOI4ModLoader;

/// <summary>
/// The loader's own performance parts, compiled into version.dll (bootstrap\perf): the game's heap on mimalloc, and
/// its zlib on zlib-ng. The game functions they take over are found by signature here; the native code only does
/// what runs on every game thread.
/// </summary>
public static unsafe class PerfNative
{
    // ---- the game's zlib 1.2.8, linked into hoi4.exe ----

    /// <summary>inflate(strm, flush): the one function with zlib's "incorrect header check".</summary>
    [Signature] public const string ZlibInflate = "89 54 24 10 53 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 58 8B FA 4C 8B E9 48 85 C9 0F 84";

    /// <summary>inflateInit2_(strm, windowBits, version, stream size): checks the version's first digit and the stream's size 0x58.</summary>
    [Signature] public const string ZlibInflateInit2 = "40 53 57 48 83 EC 28 8B FA 48 8B D9 4D 85 C0 0F 84 ?? ?? ?? ?? 41 80 38 31 0F 85 ?? ?? ?? ??";

    /// <summary>inflateEnd(strm): the stream's state at +0x28, its allocator's free at +0x38 and opaque at +0x40.</summary>
    [Signature] public const string ZlibInflateEnd = "40 53 48 83 EC 20 48 8B D9 48 85 C9 74 ?? 48 8B 41 28 48 85 C0 74 ?? 4C 8B 41 38 4D 85 C0 74 ??";

    /// <summary>inflateInit(strm, version, stream size): inflateInit2_ with the default 15 window bits, the same checks.</summary>
    [Signature] public const string ZlibInflateInit = "40 53 48 83 EC 20 48 8B D9 48 85 D2 0F 84 ?? ?? ?? ?? 80 3A 31 0F 85 ?? ?? ?? ?? 41 83 F8 58";

    /// <summary>inflateReset(strm): zeroes the totals at +0x2C and +0x34 and the state at +0x14, +0x1C and 0.</summary>
    [Signature] public const string ZlibInflateReset = "48 8B C1 48 85 C9 0F 84 ?? ?? ?? ?? 48 8B 49 28 48 85 C9 74 ?? 33 D2 48 89 51 2C 89 51 34 48 8B 48 28";

    /// <summary>deflateEnd(strm): the stream's state at +0x28, then its status at +8 compared with the states it allows.</summary>
    [Signature] public const string ZlibDeflateEnd = "48 89 5C 24 08 57 48 83 EC 20 48 8B D9 48 85 C9 0F 84 ?? ?? ?? ?? 48 8B 49 28 48 85 C9 0F 84 ?? ?? ?? ?? 8B 79 08 8D 47 D6";

    /// <summary>adler32(adler, buf, len): the sum split into two 16-bit halves, compared with 65521 (0xFFF1).</summary>
    [Signature] public const string ZlibAdler32 = "44 8B C9 4C 8B D2 41 C1 E9 10 0F B7 C9 41 83 F8 01 75 ?? 0F B6 12 03 D1 81 FA F1 FF 00 00";

    /// <summary>deflateInit2_(strm, level, method, windowBits, memLevel, strategy, version, stream size): saves the arguments, level 1 the floor.</summary>
    [Signature] public const string ZlibDeflateInit2 = "40 53 57 41 54 41 56 41 57 48 83 EC 20 48 8B 84 24 80 00 00 00 41 BE 01 00 00 00 44 8B 64 24 78";

    /// <summary>deflate(strm, flush): the stream's state at +0x28, then flush compared with 5.</summary>
    [Signature] public const string ZlibDeflate = "40 53 57 41 56 48 83 EC 20 44 8B F2 48 8B F9 48 85 C9 0F 84 ?? ?? ?? ?? 48 8B 59 28 48 85 DB 0F 84 ?? ?? ?? ?? 83 FA 05";

    /// <summary>deflateReset(strm): the stream's state at +0x28, its allocator at +0x30.</summary>
    [Signature] public const string ZlibDeflateReset = "48 89 5C 24 10 57 48 83 EC 20 48 8B D9 48 85 C9 0F 84 ?? ?? ?? ?? 48 8B 79 28 48 85 FF 0F 84 ?? ?? ?? ?? 48 83 79 30 00";

    /// <summary>
    /// crc32(crc, buf, len): an empty buffer gives 0, otherwise a jump to crc32_little. The match is the jump's
    /// last byte before the address; crc32_little is its target.
    /// </summary>
    [Signature] public const string ZlibCrc32 = "48 85 D2 75 03 33 C0 C3 E9";

    /// <summary>Installs both parts as the core config asks; each is logged on, or off with its reason.</summary>
    internal static void Install(ConfigFile config, Logger log)
    {
        var mimalloc = config.Bind("Memory", "Mimalloc", true, "Serve the game's own allocations up to 16 MB from the mimalloc allocator.");
        var zlibNg = config.Bind("Compression", "ZlibNg", true, "Compress and decompress with zlib-ng instead of the game's own zlib.");
        var levelCap = Math.Clamp(config.Bind("Compression", "DeflateLevelCap", 0, "Cap for the compression level the game asks zlib for. 0: no cap."), 0, 9);
        if (!NativeLibrary.TryLoad(Path.Combine(Loader.GameDir, "version.dll"), out var version)) version = 0;
        if (version == 0)
        {
            log.Error("performance parts: version.dll has none of them (an older one is in the game folder)");
            return;
        }
        if (mimalloc)
        {
            var result = (int)Call(version, "hm_heap_install");
            log.Info(result == 1 ? "mimalloc: the game's allocations up to 16 MB" : $"mimalloc: off ({(result == -1 ? "Wine" : result == -2 ? "the game's heap imports not found" : result == -3 ? "another hook is on the game's heap" : "ntdll's heap functions could not be taken over")})");
        }
        if (zlibNg)
        {
            ulong* game = stackalloc ulong[11];
            void Found(int at, string pattern)
            {
                try { game[at] = (ulong)Sig.Find(pattern); }
                catch (InvalidOperationException) { game[at] = 0; } // not in this game: the native code leaves that one alone
            }
            Found(0, ZlibDeflateInit2);
            Found(1, ZlibDeflate);
            Found(2, ZlibDeflateEnd);
            Found(3, ZlibDeflateReset);
            Found(4, ZlibInflateInit2);
            Found(5, ZlibInflateInit);
            Found(6, ZlibInflate);
            Found(7, ZlibInflateEnd);
            Found(8, ZlibInflateReset);
            Found(9, ZlibCrc32);
            // What crc32 jumps to for a buffer is the one to replace: crc32_little.
            if (game[9] != 0) game[9] = (ulong)((nint)game[9] + 13 + *(int*)((nint)game[9] + 9));
            Found(10, ZlibAdler32);
            var hooked = (int)Call(version, "hm_zlib_install", (nint)game, levelCap);
            log.Info(hooked == 11 ? "zlib-ng: the game's zlib" : $"zlib-ng: {hooked} of 11 functions");
        }
    }

    private static long Call(nint version, string name, nint a = 0, nint b = 0)
    {
        if (!NativeLibrary.TryGetExport(version, name, out var function)) throw new EntryPointNotFoundException($"{name} is not in version.dll");
        return ((delegate* unmanaged<nint, nint, long>)function)(a, b);
    }
}
