using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Saves are written in the background. A save the game writes under <c>save games</c> goes to memory first; once the
/// game closes it, a thread of our own writes it: to a temporary file next to the save, flushed, then moved over the
/// save, so an interrupted write leaves the old save whole. Whatever could look at the save before it is there (a
/// file opened, deleted or moved in the save games folder, PhysFS shutting down, the game exiting) first waits for
/// the saves still to be written. While a multiplayer transfer runs, nothing is held back.
/// </summary>
internal static unsafe partial class SaveSpool
{
    /// <summary>Whether saves are written in the background.</summary>
    internal readonly record struct Settings(bool Enabled);

    [Function(CallingConventions.Microsoft)] internal delegate nint OpenWriteFn(nint name, int appending);
    [Function(CallingConventions.Microsoft)] internal delegate long BytesFn(nint file, nint buffer, ulong length);
    [Function(CallingConventions.Microsoft)] internal delegate long ObjectsFn(nint file, nint buffer, uint size, uint count);
    [Function(CallingConventions.Microsoft)] internal delegate int FileFn(nint file);
    [Function(CallingConventions.Microsoft)] internal delegate int SetBufferFn(nint file, ulong size);
    [Function(CallingConventions.Microsoft)] internal delegate long FileLongFn(nint file);
    [Function(CallingConventions.Microsoft)] internal delegate int SeekFn(nint file, ulong position);
    [Function(CallingConventions.Microsoft)] internal delegate nint PathFn(nint path);
    [Function(CallingConventions.Microsoft)] internal delegate int StatFn(nint path, nint stat);
    [Function(CallingConventions.Microsoft)] internal delegate int EnumerateFn(nint dir, nint callback, nint data);
    [Function(CallingConventions.Microsoft)] internal delegate int DeinitFn();

    // A save held in memory may grow to this much; a larger one is not written at all.
    private const ulong MostBytes = 512UL << 20;

    // Where the previous load's queue is put, so the next load can let it finish: a delegate, the one type both loads share.
    private const string PreviousQueue = "Performance.SaveSpool.Queue";

    private static readonly ConcurrentDictionary<nint, Spool> Handles = new();
    private static readonly CommitQueue Queue = new(8);
    private static int _open; // saves held in memory now: none, and no file handle needs a lookup

    private static bool _active;
    private static Func<bool> _transferActive = () => false;
    private static delegate* unmanaged<nint> _getWriteDir;
    private static IHook<OpenWriteFn>? _openWrite;
    private static IHook<BytesFn>? _writeBytes, _readBytes;
    private static IHook<ObjectsFn>? _write, _read;
    private static IHook<FileFn>? _flush, _eof, _close, _delete, _exists;
    private static IHook<SetBufferFn>? _setBuffer;
    private static IHook<FileLongFn>? _tell, _fileLength;
    private static IHook<SeekFn>? _seek;
    private static IHook<PathFn>? _openRead, _findDir, _enumerateFiles, _realDir;
    private static IHook<StatFn>? _stat;
    private static IHook<EnumerateFn>? _enumerate;
    private static IHook<DeinitFn>? _deinit;
    private static delegate* unmanaged<nint, nint, uint, int> _moveFile;
    private static delegate* unmanaged<nint, int> _deleteFile;
    private static delegate* unmanaged<uint, void> _exit;
    private static int _exiting;

    /// <summary>
    /// Installs the spool: the seven exports a held save cannot do without, else nothing; the rest, the file barriers
    /// and the exit barrier each on their own. What fails is logged and off.
    /// </summary>
    internal static void Install(Settings settings, Logger log, Func<bool> transferActive)
    {
        // The plugin loads again when the multiplayer mode changes: the saves the last load still holds reach the disk first.
        (AppDomain.CurrentDomain.GetData(PreviousQueue) as Action)?.Invoke();
        AppDomain.CurrentDomain.SetData(PreviousQueue, (Action)Queue.Dispose);
        _transferActive = transferActive;
        if (!settings.Enabled) return;
        try
        {
            // Everything is found before anything is hooked, so a game update leaves no half-installed spool behind.
            var open = Sig.Find(Signatures.PhysfsDoOpenWrite);
            var writeBytes = Sig.Find(Signatures.PhysfsWriteBytes);
            var flush = Sig.Find(Signatures.PhysfsFlush);
            var tell = Sig.Find(Signatures.PhysfsTell);
            var seek = Sig.Find(Signatures.PhysfsSeek);
            var fileLength = Sig.Find(Signatures.PhysfsFileLength);
            var close = Sig.Find(Signatures.PhysfsClose);
            _getWriteDir = (delegate* unmanaged<nint>)Sig.Find(Signatures.PhysfsGetWriteDir);
            _openWrite = Patches.Hook<OpenWriteFn>(open, OpenWrite);
            _writeBytes = Patches.Hook<BytesFn>(writeBytes, WriteBytes);
            _flush = Patches.Hook<FileFn>(flush, Flush);
            _tell = Patches.Hook<FileLongFn>(tell, Tell);
            _seek = Patches.Hook<SeekFn>(seek, Seek);
            _fileLength = Patches.Hook<FileLongFn>(fileLength, FileLength);
            _close = Patches.Hook<FileFn>(close, Close);
        }
        catch (Exception e) { log.Error($"save spool: off: {e.Message}"); return; }
        var hooks = 7;
        void More<T>(string what, string signature, Func<nint, IHook<T>> hook) => Part.Try(log, what, () => { hook(Sig.Find(signature)); hooks++; });
        More("the save's writes", Signatures.PhysfsWrite, at => _write = Patches.Hook<ObjectsFn>(at, WriteObjects));
        More("the save's buffer size", Signatures.PhysfsSetBuffer, at => _setBuffer = Patches.Hook<SetBufferFn>(at, SetBuffer));
        More("the save's end", Signatures.PhysfsEof, at => _eof = Patches.Hook<FileFn>(at, Eof));
        More("the save's reads", Signatures.PhysfsReadBytes, at => _readBytes = Patches.Hook<BytesFn>(at, ReadBytes));
        More("the save's object reads", Signatures.PhysfsRead, at => _read = Patches.Hook<ObjectsFn>(at, ReadObjects));
        _active = true;
        // The barriers: the calls that could see a save before it is on the disk.
        More("the save games' reads", Signatures.PhysfsOpenRead, at => _openRead = Patches.Hook<PathFn>(at, name => { Barrier(name); return _openRead!.OriginalFunction(name); }));
        More("the save games' lookup", Signatures.PhysfsFindDir, at => _findDir = Patches.Hook<PathFn>(at, name => { Barrier(name); return _findDir!.OriginalFunction(name); }));
        if (_findDir == null) // the two callers of that search wait on their own then
        {
            More("the save games' existence check", Signatures.PhysfsExists, at => _exists = Patches.Hook<FileFn>(at, name => { Barrier(name); return _exists!.OriginalFunction(name); }));
            More("the save games' real folder", Signatures.PhysfsGetRealDir, at => _realDir = Patches.Hook<PathFn>(at, name => { Barrier(name); return _realDir!.OriginalFunction(name); }));
        }
        More("the save games' deletions", Signatures.PhysfsDelete, at => _delete = Patches.Hook<FileFn>(at, name => { Barrier(name); return _delete!.OriginalFunction(name); }));
        More("the save games' stats", Signatures.PhysfsStat, at => _stat = Patches.Hook<StatFn>(at, (name, stat) => { Barrier(name); return _stat!.OriginalFunction(name, stat); }));
        More("the save games' listings", Signatures.PhysfsEnumerate, at => _enumerate = Patches.Hook<EnumerateFn>(at, (dir, callback, data) => { Barrier(dir); return _enumerate!.OriginalFunction(dir, callback, data); }));
        More("the save games' file lists", Signatures.PhysfsEnumerateFiles, at => _enumerateFiles = Patches.Hook<PathFn>(at, dir => { Barrier(dir); return _enumerateFiles!.OriginalFunction(dir); }));
        More("PhysFS shutting down", Signatures.PhysfsDeinit, at => _deinit = Patches.Hook<DeinitFn>(at, Deinit));
        nint moveFile = (nint)(delegate* unmanaged<nint, nint, uint, int>)&MoveFile, deleteFile = (nint)(delegate* unmanaged<nint, int>)&DeleteFile;
        Part.Try(log, "the save games' moves and deletions", () =>
        {
            var exe = NativeLibrary.GetMainProgramHandle();
            foreach (var slot in ImportSlots(exe, "kernel32.dll", "MoveFileExW"))
            {
                var before = Replace(slot, moveFile);
                if (before == moveFile) continue;
                if (_moveFile == null) _moveFile = (delegate* unmanaged<nint, nint, uint, int>)before;
                hooks++;
            }
            foreach (var slot in ImportSlots(exe, "kernel32.dll", "DeleteFileW"))
            {
                var before = Replace(slot, deleteFile);
                if (before == deleteFile) continue;
                if (_deleteFile == null) _deleteFile = (delegate* unmanaged<nint, int>)before;
                hooks++;
            }
        });
        Part.Try(log, "the game's exit", () =>
        {
            var exe = NativeLibrary.GetMainProgramHandle();
            var slots = ImportSlots(exe, "kernel32.dll", "ExitProcess");
            slots.AddRange(ImportSlots(exe, "api-ms-win-core-processthreads-l1-1-0.dll", "ExitProcess"));
            if (NativeLibrary.TryLoad("ucrtbase.dll", out var crt)) // the C runtime ends the game through its own import
            {
                slots.AddRange(ImportSlots(crt, "api-ms-win-core-processthreads-l1-1-0.dll", "ExitProcess"));
                slots.AddRange(ImportSlots(crt, "kernel32.dll", "ExitProcess"));
            }
            nint exit = (nint)(delegate* unmanaged<uint, void>)&Exit;
            var any = false;
            foreach (var slot in slots)
            {
                var before = Replace(slot, exit);
                if (before == exit) continue;
                if (_exit == null) _exit = (delegate* unmanaged<uint, void>)before;
                any = true;
            }
            if (!any) throw new InvalidOperationException("the game's ExitProcess import was not found");
            hooks++;
        });
        log.Info($"saves are written in the background ({hooks} hooks)");
    }

    /// <summary>
    /// The import slots of <paramref name="module"/> that hold the address of <paramref name="dll"/>!<paramref name="name"/>:
    /// the pointers the module's calls go through.
    /// </summary>
    internal static List<nint> ImportSlots(nint module, string dll, string name)
    {
        var slots = new List<nint>();
        var headers = module + *(int*)(module + 0x3C);
        var imports = *(int*)(headers + 24 + 112 + 8); // IMAGE_DIRECTORY_ENTRY_IMPORT
        for (var descriptor = module + imports; imports != 0 && *(int*)(descriptor + 12) != 0; descriptor += 20)
        {
            if (!string.Equals(Marshal.PtrToStringAnsi(module + *(int*)(descriptor + 12)), dll, StringComparison.OrdinalIgnoreCase)) continue;
            var names = module + (*(int*)descriptor != 0 ? *(int*)descriptor : *(int*)(descriptor + 16));
            for (var slot = module + *(int*)(descriptor + 16); *(nint*)names != 0; names += 8, slot += 8)
                if ((*(ulong*)names & (1UL << 63)) == 0 && Marshal.PtrToStringAnsi(module + (int)*(uint*)names + 2) == name) slots.Add(slot);
        }
        return slots;
    }

    /// <summary>Points the import <paramref name="slot"/> at <paramref name="function"/>: what it held before.</summary>
    private static nint Replace(nint slot, nint function)
    {
        var before = *(nint*)slot;
        byte* raw = stackalloc byte[16];
        *(nint*)raw = before;
        *(nint*)(raw + 8) = function;
        Patches.Bytes(slot, Convert.ToHexString(new ReadOnlySpan<byte>(raw, 8)), Convert.ToHexString(new ReadOnlySpan<byte>(raw + 8, 8)));
        return before;
    }

    // ---- a save held in memory ----

    /// <summary>A save on its way to the disk: where it goes and what was written so far.</summary>
    private sealed class Spool(string target)
    {
        internal readonly string Target = target;
        internal readonly MemoryStream Data = new(4 << 20); // room for a save before there is any
        internal bool Overflowed;

        /// <summary>
        /// <paramref name="length"/> bytes from <paramref name="buffer"/> at the current position; the save grows as
        /// it needs. -1 once the save is past the limit or cannot grow: it is not written to the disk then.
        /// </summary>
        internal long Write(nint buffer, ulong length)
        {
            if (length == 0) return 0;
            if (buffer == 0 || Overflowed) return -1;
            var position = (ulong)Data.Position;
            var end = position + length;
            if (end < position || end > MostBytes) { Overflowed = true; return -1; }
            try
            {
                if (end > (ulong)Data.Length) Data.SetLength((long)end);
                Data.Write(new ReadOnlySpan<byte>((void*)buffer, (int)length));
                return (long)length;
            }
            catch (Exception e) when (e is IOException or OutOfMemoryException) { Overflowed = true; return -1; }
        }

        /// <summary>Moves the position, growing the save with zeros when it lies beyond its end.</summary>
        internal bool Seek(ulong position)
        {
            if (position > MostBytes) return false;
            try
            {
                if (position > (ulong)Data.Length) Data.SetLength((long)position);
                Data.Position = (long)position;
                return true;
            }
            catch (Exception e) when (e is IOException or OutOfMemoryException) { return false; }
        }
    }

    private static Spool? Find(nint file) => Volatile.Read(ref _open) == 0 || file == 0 ? null : Handles.GetValueOrDefault(file);

    /// <summary>Whether a file handle the game hands PhysFS is a save held in memory: it must never reach PhysFS's own code.</summary>
    internal static bool IsSpool(nint file) => Find(file) != null;

    /// <summary>
    /// The handle a save is written through instead of a file: null unless the game opens a save of its own for
    /// writing, outside a multiplayer transfer.
    /// </summary>
    private static nint OpenSpool(nint name)
    {
        if (!_active || name == 0 || _transferActive() || !IsSavePath((byte*)name)) return 0;
        var dir = _getWriteDir();
        if (dir == 0 || *(byte*)dir == 0 || !SavePath(Marshal.PtrToStringUTF8(dir) ?? "", Marshal.PtrToStringUTF8(name) ?? "", out var path)) return 0;
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        Spool spool;
        nint handle;
        try { spool = new Spool(path); handle = (nint)NativeMemory.AllocZeroed((nuint)0x40); }
        catch (OutOfMemoryException) { return 0; }
        Handles[handle] = spool;
        Interlocked.Increment(ref _open);
        return handle;
    }

    /// <summary>Closes a held save: it goes to the queue, or straight to the disk when the queue will not take it.</summary>
    private static int Close(nint file)
    {
        if (!Handles.TryRemove(file, out var spool)) return _close!.OriginalFunction(file);
        Interlocked.Decrement(ref _open);
        NativeMemory.Free((void*)file);
        if (spool.Overflowed) return 0;
        spool.Data.TryGetBuffer(out var bytes);
        bytes = bytes[..(int)spool.Data.Length];
        var written = false;
        try { written = Queue.Submit(spool.Target, bytes); }
        catch (Exception) { }
        return written || Put(spool.Target, bytes, sync: true) ? 1 : 0;
    }

    // ---- the waits for the saves still to be written ----

    /// <summary>A path of the save games folder is about to be looked at: the saves held back are written first.</summary>
    private static void Barrier(nint path)
    {
        if (Queue.Pending && MentionsSaves((byte*)path)) Queue.Wait(0);
    }

    private static void WideBarrier(nint path)
    {
        if (Queue.Pending && MentionsSaves((ushort*)path)) Queue.Wait(0);
    }

    // ---- what the game calls: the exports of PhysFS ----

    private static nint OpenWrite(nint name, int appending)
    {
        if (appending == 0)
        {
            var handle = OpenSpool(name);
            if (handle != 0) return handle;
        }
        Barrier(name);
        return _openWrite!.OriginalFunction(name, appending);
    }

    private static long WriteBytes(nint file, nint buffer, ulong length) =>
        Find(file) is { } spool ? spool.Write(buffer, length) : _writeBytes!.OriginalFunction(file, buffer, length);

    private static long WriteObjects(nint file, nint buffer, uint size, uint count)
    {
        if (Find(file) is not { } spool) return _write!.OriginalFunction(file, buffer, size, count);
        if (size == 0 || count == 0) return 0;
        var total = (ulong)size * count;
        return spool.Write(buffer, total) == (long)total ? count : -1;
    }

    private static int Flush(nint file) => Find(file) != null ? 1 : _flush!.OriginalFunction(file);

    private static int SetBuffer(nint file, ulong size) => Find(file) != null ? 1 : _setBuffer!.OriginalFunction(file, size);

    private static int Eof(nint file)
    {
        if (Find(file) is not { } spool) return _eof!.OriginalFunction(file);
        return spool.Data.Position >= spool.Data.Length ? 1 : 0;
    }

    private static long ReadBytes(nint file, nint buffer, ulong length) => Find(file) != null ? -1 : _readBytes!.OriginalFunction(file, buffer, length);

    private static long ReadObjects(nint file, nint buffer, uint size, uint count) => Find(file) != null ? -1 : _read!.OriginalFunction(file, buffer, size, count);

    private static long Tell(nint file) => Find(file) is { } spool ? spool.Data.Position : _tell!.OriginalFunction(file);

    private static int Seek(nint file, ulong position) => Find(file) is { } spool ? (spool.Seek(position) ? 1 : 0) : _seek!.OriginalFunction(file, position);

    private static long FileLength(nint file) => Find(file) is { } spool ? spool.Data.Length : _fileLength!.OriginalFunction(file);

    /// <summary>PHYSFS_deinit: PhysFS is going away, so the saves held back are written while it is still there.</summary>
    private static int Deinit()
    {
        if (Queue.Pending) Queue.Wait(0);
        return _deinit!.OriginalFunction();
    }

    // ---- what the game calls through its imports ----

    [UnmanagedCallersOnly]
    private static int MoveFile(nint existing, nint next, uint flags)
    {
        WideBarrier(existing);
        WideBarrier(next);
        return _moveFile(existing, next, flags);
    }

    [UnmanagedCallersOnly]
    private static int DeleteFile(nint name)
    {
        WideBarrier(name);
        return _deleteFile(name);
    }

    /// <summary>Before the process ends, the saves held back are written: at most 15 seconds.</summary>
    [UnmanagedCallersOnly]
    private static void Exit(uint code)
    {
        if (Interlocked.Exchange(ref _exiting, 1) == 0) { try { Queue.Wait(15_000); } catch (Exception) { } }
        _exit(code);
    }
}
