using System.Runtime.InteropServices;

namespace Performance;

/// <summary>
/// The save spool's disk side: which paths are saves, where a held save goes, the file calls that put it there
/// whole, and the queue that does so in the background.
/// </summary>
internal static unsafe partial class SaveSpool
{
    private const string Folder = "save games/", Needle = "save games";
    private static int _syncTemp, _asyncTemp; // the numbering of temporary files, in a hurry and in the background

    // ---- paths ----

    private static byte Lower(byte c) => c is >= (byte)'A' and <= (byte)'Z' ? (byte)(c + 32) : c;
    private static byte Slash(byte c) => c == (byte)'\\' ? (byte)'/' : Lower(c);

    /// <summary>
    /// Whether the game asks PhysFS to write a save of its own: <c>save games/…</c> ending in <c>.hoi4</c> or
    /// <c>.tmp</c>, with a name of its own in between, and no drive, wildcard or parent folder in it.
    /// </summary>
    internal static bool IsSavePath(byte* name)
    {
        if (name == null || *name == 0) return false;
        while (*name is (byte)'/' or (byte)'\\') name++;
        uint length = 0;
        for (var p = name; *p != 0; p++)
        {
            if (*p is (byte)':' or (byte)'*' or (byte)'?') return false;
            // ".." as a whole folder name goes up: not a save of this folder
            if ((p == name || p[-1] is (byte)'/' or (byte)'\\') && p[0] == (byte)'.' && p[1] == (byte)'.' && (p[2] == 0 || p[2] is (byte)'/' or (byte)'\\')) return false;
            if (++length > 512) return false;
        }
        if (length < Folder.Length + 5) return false;
        for (var i = 0; i < Folder.Length; i++)
            if (Slash(name[i]) != Folder[i]) return false;
        return Ends(name, length, ".hoi4") || Ends(name, length, ".tmp");
    }

    /// <summary>The name's last characters, whatever their case, with at least one character of its own before them.</summary>
    private static bool Ends(byte* name, uint length, string suffix)
    {
        if (length < Folder.Length + suffix.Length + 1) return false;
        var tail = name + length - suffix.Length;
        for (var i = 0; i < suffix.Length; i++)
            if (Lower(tail[i]) != suffix[i]) return false;
        return true;
    }

    /// <summary>
    /// Whether a path is in, or could lead to, the save games folder: it says so whatever its case. An empty path or
    /// a bare root could be anything, so those count too.
    /// </summary>
    internal static bool MentionsSaves(byte* path)
    {
        if (path == null || *path == 0) return true;
        if (*path is (byte)'/' or (byte)'\\' && path[1] == 0) return true;
        for (var p = path; *p != 0; p++)
        {
            var k = 0;
            while (k < Needle.Length && p[k] != 0 && Lower(p[k]) == Needle[k]) k++;
            if (k == Needle.Length) return true;
        }
        return false;
    }

    /// <summary><see cref="MentionsSaves(byte*)"/> for a Windows path.</summary>
    internal static bool MentionsSaves(ushort* path)
    {
        if (path == null) return false;
        for (var p = path; *p != 0; p++)
        {
            var k = 0;
            while (k < Needle.Length && p[k] != 0)
            {
                var c = p[k];
                if (c is >= (ushort)'A' and <= (ushort)'Z') c += (ushort)' ';
                if (c != Needle[k]) break;
                k++;
            }
            if (k == Needle.Length) return true;
        }
        return false;
    }

    /// <summary>
    /// Where a held save goes: PhysFS's write folder and the save's own name joined, with backslashes. False for a
    /// name with a drive, a wildcard or a parent folder in it, or one too long to be one.
    /// </summary>
    internal static bool SavePath(string writeFolder, string name, out string path)
    {
        path = "";
        if (writeFolder.Length == 0 || name.Length == 0 || name.Length > 1024) return false;
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] is ':' or '*' or '?') return false;
            if (name[i] == '.' && i + 1 < name.Length && name[i + 1] == '.' && (i == 0 || name[i - 1] is '/' or '\\')
                && (i + 2 >= name.Length || name[i + 2] is '/' or '\\')) return false;
        }
        var folder = writeFolder.Replace('/', '\\').TrimEnd('\\');
        var relative = name.TrimStart('/', '\\').Replace('/', '\\');
        if (folder.Length == 0 || relative.Length == 0) return false;
        path = folder + "\\" + relative;
        return true;
    }

    /// <summary>
    /// A path the file calls take however long: an absolute one under 200 characters as it is (slashes as
    /// backslashes); a longer or relative one made full and extended (<c>\\?\</c>), so that its length is not limited.
    /// </summary>
    internal static string Full(string path)
    {
        var normal = path.Replace('/', '\\');
        if (Extended(normal)) return normal;
        var absolute = normal.Length >= 3 && char.IsAsciiLetter(normal[0]) && normal[1] == ':' && normal[2] == '\\' || normal.StartsWith(@"\\");
        if (!absolute || normal.Length >= 200)
        {
            string full;
            try { full = Path.GetFullPath(normal); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { full = ""; }
            if (full.Length > 0)
            {
                if (Extended(full)) return full;
                return full.StartsWith(@"\\") ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
            }
            if (absolute) return normal.StartsWith(@"\\") ? @"\\?\UNC\" + normal[2..] : @"\\?\" + normal;
        }
        return normal;
    }

    private static bool Extended(string path) => path.Length >= 4 && path[0] == '\\' && path[1] == '\\' && path[2] is '?' or '.' && path[3] == '\\';

    // ---- the file calls ----

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint templateFile);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteFile(nint file, nint buffer, uint length, out uint written, nint overlapped);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlushFileBuffers(nint file);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteFileW(string name);
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileExW(string existing, string next, uint flags);

    private const uint GenericWrite = 0x40000000, CreateAlways = 2, SequentialScan = 0x08000000, Normal = 0x80;
    private const uint SharingViolation = 32, AccessDenied = 5, FileNotFound = 2, PathNotFound = 3;
    private const uint ReplaceExisting = 1, WriteThrough = 8;
    private const int ChunkBytes = 64 << 20;

    /// <summary>
    /// Puts a save on the disk whole: through a temporary file next to it that is flushed and then moved over the
    /// save. In the background a file someone else still holds is tried again for a moment; in a hurry, when the
    /// save could not be queued, not.
    /// </summary>
    internal static bool Put(string target, ArraySegment<byte> bytes, bool sync)
    {
        try
        {
            var full = sync ? target : Full(target);
            var temporary = sync ? $"{target}.{Environment.ProcessId}.{Interlocked.Increment(ref _syncTemp)}.tmp_sync"
                : Full($"{full}.{Environment.ProcessId}.{Interlocked.Increment(ref _asyncTemp)}.tmp_commit");
            var file = sync ? CreateFileW(temporary, GenericWrite, 0, 0, CreateAlways, Normal, 0) : CreateWithRetry(temporary);
            if (file == -1) return false;
            var ok = true;
            for (var offset = 0; offset < bytes.Count && ok;)
            {
                var length = Math.Min(bytes.Count - offset, ChunkBytes);
                uint written;
                fixed (byte* at = &bytes.Array![bytes.Offset])
                    ok = WriteFile(file, (nint)(at + offset), (uint)length, out written, 0) && written > 0;
                offset += (int)written;
            }
            var flushed = !ok || FlushFileBuffers(file); // only what was written is flushed
            var closed = CloseHandle(file);
            if (!sync && !(flushed && closed)) ok = false; // in a hurry their failures are not looked at
            if (!ok)
            {
                if (sync) _ = DeleteFileW(temporary);
                else _ = DeleteWithRetry(temporary);
                return false;
            }
            return sync ? MoveFileExW(temporary, target, ReplaceExisting | WriteThrough) : MoveWithRetry(temporary, full);
        }
        catch (Exception) { return false; }
    }

    /// <summary>Opens the temporary file for writing; one someone else still holds (a scanner, an indexer) is tried twice more.</summary>
    private static nint CreateWithRetry(string path)
    {
        foreach (var wait in new[] { 5u, 15u, 0u })
        {
            var file = CreateFileW(path, GenericWrite, 0, 0, CreateAlways, Normal | SequentialScan, 0);
            if (file != -1) return file;
            var error = Marshal.GetLastPInvokeError();
            if (error != SharingViolation && error != AccessDenied) return -1;
            if (wait > 0) Kernel.Sleep(wait);
        }
        return -1;
    }

    /// <summary>Removes the file; one someone else still holds is tried twice more, and one already gone counts as removed.</summary>
    private static bool DeleteWithRetry(string path)
    {
        foreach (var wait in new[] { 5u, 15u, 0u })
        {
            if (DeleteFileW(path)) return true;
            var error = Marshal.GetLastPInvokeError();
            if (error == FileNotFound || error == PathNotFound) return true;
            if (error != SharingViolation && error != AccessDenied) return false;
            if (wait > 0) Kernel.Sleep(wait);
        }
        return false;
    }

    /// <summary>Moves the finished temporary file over the save, replacing it; one someone still reads is tried for a while longer.</summary>
    private static bool MoveWithRetry(string temporary, string target)
    {
        foreach (var wait in new uint[] { 5, 10, 20, 40, 80, 160, 320, 0 })
        {
            if (MoveFileExW(temporary, target, ReplaceExisting | WriteThrough)) return true;
            var error = Marshal.GetLastPInvokeError();
            if (error != SharingViolation && error != AccessDenied) return false;
            if (wait > 0) Kernel.Sleep(wait);
        }
        return false;
    }

    // ---- the queue ----

    /// <summary>
    /// The saves waiting for the disk, at most <paramref name="depth"/> of them, and the thread that writes them one
    /// at a time. The thread is made when the first save comes.
    /// </summary>
    internal sealed class CommitQueue(int depth)
    {
        private readonly Queue<(string Target, ArraySegment<byte> Bytes)> _jobs = new();
        private readonly object _gate = new();
        private Thread? _worker;
        private bool _open = true, _stop;
        private int _pending;

        /// <summary>A save is still to be written, or is being written now.</summary>
        internal bool Pending => Volatile.Read(ref _pending) != 0;

        /// <summary>
        /// Hands a save to the thread, waiting while the queue is full. False once the queue has shut, or when the
        /// thread cannot be made.
        /// </summary>
        internal bool Submit(string target, ArraySegment<byte> bytes)
        {
            lock (_gate)
            {
                while (_open && _jobs.Count >= depth) Monitor.Wait(_gate);
                if (!_open) return false;
                if (_worker == null)
                {
                    try
                    {
                        _worker = new Thread(Loop) { IsBackground = true, Name = "Performance save spool" };
                        _worker.Start();
                    }
                    catch (Exception e) when (e is OutOfMemoryException or ThreadStateException) { _worker = null; return false; }
                }
                _jobs.Enqueue((target, bytes));
                _pending++;
                Monitor.PulseAll(_gate);
                return true;
            }
        }

        /// <summary>
        /// Waits until every save is on the disk: as long as it takes, or at most <paramref name="timeoutMs"/>. False
        /// when the time is over and some are still coming.
        /// </summary>
        internal bool Wait(int timeoutMs)
        {
            lock (_gate)
            {
                var deadline = Environment.TickCount64 + timeoutMs;
                while (_pending > 0)
                {
                    if (timeoutMs <= 0) Monitor.Wait(_gate);
                    else
                    {
                        var left = deadline - Environment.TickCount64;
                        if (left <= 0 || !Monitor.Wait(_gate, (int)Math.Min(left, int.MaxValue))) return _pending == 0;
                    }
                }
                return true;
            }
        }

        /// <summary>Stops taking saves, waits for the queued ones, and lets the thread go.</summary>
        internal void Dispose()
        {
            Thread? worker;
            lock (_gate)
            {
                _open = false;
                Monitor.PulseAll(_gate);
                Wait(0);
                _stop = true;
                Monitor.PulseAll(_gate);
                worker = _worker;
            }
            worker?.Join();
        }

        private void Loop()
        {
            Cpu.SteerHandleToSlowCores(-2); // the slow cores are asked for: nothing in play waits on this thread
            for (;;)
            {
                (string Target, ArraySegment<byte> Bytes) job;
                lock (_gate)
                {
                    while (_jobs.Count == 0 && !_stop) Monitor.Wait(_gate);
                    if (_jobs.Count == 0) return;
                    job = _jobs.Dequeue();
                    Monitor.PulseAll(_gate);
                }
                try { Put(job.Target, job.Bytes, sync: false); }
                catch (Exception) { } // a save that cannot be written is lost either way: the next one must not be
                finally
                {
                    lock (_gate)
                    {
                        _pending--;
                        Monitor.PulseAll(_gate);
                    }
                }
            }
        }
    }
}
