using System.Runtime.InteropServices;
namespace Performance;

/// <summary>
/// While the game loads, a file it opens only to read gets Windows' sequential-scan hint, so the cache reads ahead
/// instead of guessing; and a file the table knows to be missing is not opened at all. An open that may change a
/// file forgets its folder in the table. From the game's first hourly tick on, the import only passes the calls on.
/// </summary>
internal static unsafe class SeqReadHint
{
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, GenericAll = 0x10000000, Delete = 0x00010000, WriteData = 2, AppendData = 4;
    private const uint OpenExisting = 3, BackupSemantics = 0x02000000, DeleteOnClose = 0x04000000, OpenReparsePoint = 0x00200000;
    private const uint RandomAccess = 0x10000000, Overlapped = 0x40000000, NoBuffering = 0x20000000, SequentialScan = 0x08000000;

    private static VfsCache? _cache;
    private static delegate* unmanaged<nint, uint, uint, nint, uint, uint, nint, nint> _create;
    private static int _done;

    /// <summary>Takes the game's import of CreateFileW; what it held is what the calls are passed on to.</summary>
    internal static void Install(VfsCache cache)
    {
        _cache = cache;
        Volatile.Write(ref _done, cache.Done ? 1 : 0);
        if (_create != null) return;
        var slots = VfsCache.Imports("kernel32.dll", "CreateFileW");
        _create = (delegate* unmanaged<nint, uint, uint, nint, uint, uint, nint, nint>)slots[0].Held;
        foreach (var (slot, _) in slots) VfsCache.Point(slot, (nint)(delegate* unmanaged<nint, uint, uint, nint, uint, uint, nint, nint>)&Create);
    }

    /// <summary>Loading is over: the import passes its calls on.</summary>
    internal static void Stop() => Volatile.Write(ref _done, 1);

    /// <summary>
    /// What an open is: a plain read of a file that is there (neither writing, nor a folder, nor deleting, nor a link
    /// of its own), and whether it may change a file.
    /// </summary>
    internal static (bool PlainRead, bool MayChange) Kind(uint access, uint creation, uint flags, nint templateFile) =>
        (access == GenericRead && creation == OpenExisting && templateFile == 0 && (flags & (BackupSemantics | DeleteOnClose | OpenReparsePoint)) == 0,
            creation != OpenExisting || (access & (GenericWrite | GenericAll | Delete | WriteData | AppendData)) != 0);

    /// <summary>The flags of a plain read with the sequential-scan hint added, unless Windows is told how the file will be read.</summary>
    internal static uint WithHint(uint flags) => (flags & (RandomAccess | Overlapped | NoBuffering)) == 0 ? flags | SequentialScan : flags;

    /// <summary>CreateFileW.</summary>
    [UnmanagedCallersOnly]
    private static nint Create(nint name, uint access, uint share, nint security, uint creation, uint flags, nint templateFile)
    {
        // Loading over, or no table: straight on.
        if (Volatile.Read(ref _done) != 0 || _cache == null) return _create != null ? _create(name, access, share, security, creation, flags, templateFile) : -1;
        var cache = _cache;
        if (cache != null && !cache.Done)
        {
            var (plainRead, mayChange) = Kind(access, creation, flags, templateFile);
            if (plainRead)
            {
                if (name != 0 && cache.KnownMissing((ushort*)name, out var error))
                {
                    VfsCache.Fail(error);
                    return -1;
                }
                flags = WithHint(flags);
            }
            else if (name != 0 && mayChange) cache.Forget((ushort*)name);
        }
        else if (cache != null && cache.Done) Volatile.Write(ref _done, 1);
        return _create != null ? _create(name, access, share, security, creation, flags, templateFile) : -1;
    }
}
