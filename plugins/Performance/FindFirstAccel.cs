using System.Runtime.InteropServices;
namespace Performance;

/// <summary>
/// While the game loads, a folder listing (<c>folder\*</c>) of a folder the table knows to be missing fails at once,
/// and every other one is asked of Windows in its newer form: basic information and a large fetch, which reads a
/// folder in fewer calls. From the game's first hourly tick on, the import only passes the calls on.
/// </summary>
internal static unsafe class FindFirstAccel
{
    private static VfsCache? _cache;
    private static delegate* unmanaged<nint, nint, nint> _find;
    private static int _done;

    /// <summary>Takes the game's import of FindFirstFileW; what it held is what the calls are passed on to.</summary>
    internal static void Install(VfsCache cache)
    {
        _cache = cache;
        Volatile.Write(ref _done, cache.Done ? 1 : 0);
        if (_find != null) return;
        var slots = VfsCache.Imports("kernel32.dll", "FindFirstFileW");
        _find = (delegate* unmanaged<nint, nint, nint>)slots[0].Held;
        foreach (var (slot, _) in slots) VfsCache.Point(slot, (nint)(delegate* unmanaged<nint, nint, nint>)&Find);
    }

    /// <summary>Loading is over: the import passes its calls on.</summary>
    internal static void Stop() => Volatile.Write(ref _done, 1);

    /// <summary>FindFirstFileW.</summary>
    [UnmanagedCallersOnly]
    private static nint Find(nint name, nint data)
    {
        // Loading over, or no table: straight on.
        if (Volatile.Read(ref _done) != 0 || _cache == null) return _find != null ? _find(name, data) : -1;
        var upgrade = false;
        var cache = _cache;
        if (cache != null && !cache.Done && name != 0 && data != 0)
        {
            if (cache.KnownMissingFolder((ushort*)name, out var error))
            {
                VfsCache.Fail(error);
                return -1;
            }
            upgrade = true;
        }
        else if (cache != null && cache.Done) Volatile.Write(ref _done, 1);
        return upgrade ? VfsCache.ListFolder((ushort*)name, (void*)data) : _find != null ? _find(name, data) : -1;
    }
}
