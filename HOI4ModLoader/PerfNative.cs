using System.Runtime.InteropServices;

namespace HOI4ModLoader;

/// <summary>
/// The loader's own performance parts, compiled into version.dll (bootstrap\perf): the game's heap on mimalloc.
/// The native code only does what runs on every game thread; this finds it and logs whether it went in.
/// </summary>
public static unsafe class PerfNative
{
    /// <summary>Installs the parts as the core config asks; each is logged on, or off with its reason.</summary>
    internal static void Install(ConfigFile config, Logger log)
    {
        var mimalloc = config.Bind("Memory", "Mimalloc", true, "Serve the game's own allocations up to 16 MB from the mimalloc allocator.");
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
    }

    private static long Call(nint version, string name, nint a = 0, nint b = 0)
    {
        if (!NativeLibrary.TryGetExport(version, name, out var function)) throw new EntryPointNotFoundException($"{name} is not in version.dll");
        return ((delegate* unmanaged<nint, nint, long>)function)(a, b);
    }
}
