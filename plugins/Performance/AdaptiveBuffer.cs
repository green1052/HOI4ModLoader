using HOI4ModLoader;
using Reloaded.Hooks.Definitions;

namespace Performance;

/// <summary>
/// PhysFS gives a file the buffer size the game asks for, 1 MB for most of what it reads, and clears it first: for
/// the thousands of small game files that is more clearing than reading. A file opened for reading gets a buffer no
/// larger than its own length, rounded up to 4 KB (never more than asked, never under 4 KB); only asks above 64 KB are
/// looked at. A save held in memory for the background is left alone.
/// </summary>
internal static unsafe class AdaptiveBuffer
{
    private static IHook<SaveSpool.SetBufferFn>? _setBuffer;
    private static delegate* unmanaged<nint, long> _length;

    /// <summary>Installs the clamp on PHYSFS_setBuffer; what fails is logged and off.</summary>
    internal static void Install(Logger log) => Part.Try(log, "the PhysFS read buffer", () =>
    {
        _length = (delegate* unmanaged<nint, long>)Sig.Find(Signatures.PhysfsFileLength);
        _setBuffer = Patches.Hook<SaveSpool.SetBufferFn>(Sig.Find(Signatures.PhysfsSetBuffer), Set);
        log.Info("physfs read buffers: no larger than the file");
    });

    /// <summary>
    /// The buffer size for a file of <paramref name="length"/> bytes asked for with <paramref name="asked"/>: only asks
    /// above 64 KB are clamped, to the file's length rounded up to 4 KB, and never above the ask.
    /// </summary>
    internal static ulong Clamped(ulong asked, long length)
    {
        if (asked <= 65536 || length <= 0) return asked;
        var size = (ulong)length;
        if (size >= asked) return asked;
        var aligned = (size + 4095) & ~4095UL;
        if (aligned < 4096) aligned = 4096;
        return aligned < asked ? aligned : asked;
    }

    /// <summary>PHYSFS_setBuffer.</summary>
    private static int Set(nint file, ulong size)
    {
        if (SaveSpool.IsSpool(file)) return 1;
        if (file != 0 && size > 65536 && *(byte*)(file + 8) != 0) // for reading
        {
            var clamped = Clamped(size, _length(file));
            if (clamped < size) size = clamped;
        }
        return _setBuffer!.OriginalFunction(file, size);
    }
}
