using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;

namespace Performance;

/// <summary>
/// Compiled shaders on disk: what D3DCompile gave for a source before is handed back without compiling. The last 512
/// (32 MB at most) stay in memory, the rest are read from a pack file in HOI4ModLoader\cache, and new ones are added
/// to it. Only the game's own compiles are answered.
/// </summary>
internal static unsafe partial class ShaderDiskCache
{
    internal readonly record struct Key(ulong H1, ulong H2);

    // D3DCompile(source, size, source name, defines, include, entry point, target, flags, flags, out code, out errors), and D3DCreateBlob(size, out blob)
    private static delegate* unmanaged<nint, nuint, nint, nint, nint, nint, nint, uint, uint, nint, nint, int> _original, _detour = &Compile;
    private static delegate* unmanaged<nuint, out nint, int> _createBlob;

    private const int HeaderBytes = 32, MaxMacros = 2048, MaxEntries = 512, MaxRamBytes = 32 << 20, MaxPending = 512;
    private const uint Magic = 0x43425844, Version = 1, MaxBlobBytes = 16u << 20, MaxPackBytes = 128u << 20;
    private const uint GenericRead = 0x80000000, AppendData = 0x4, Synchronize = 0x100000, ShareAll = 7, OpenExisting = 3, OpenAlways = 4;
    private const uint Normal = 0x80, ReadOnlyMapping = 2, MapRead = 4, MoveReplaceExisting = 1, MoveWriteThrough = 8;

    private static Logger _log = null!;
    private static readonly nint _crumb = Breadcrumb.Label("Performance shader cache (D3DCompile)");
    private static string _dir = "", _packPath = "";
    private static ulong _salt;
    private static bool _active;
    private static uint[]? _crcTable;

    // In memory: the least recently used of the last 512 blobs (32 MB at most) goes first.
    private static readonly Lock RamGate = new();
    private static readonly Dictionary<Key, LinkedListNode<(Key Key, byte[] Bytes)>> Ram = [];
    private static readonly LinkedList<(Key Key, byte[] Bytes)> Recent = [];
    private static long _ramBytes;

    // The pack file, mapped read only for as long as the game runs: records of a header and its payload, in the order they were added.
    private static readonly Lock PackGate = new(), AppendGate = new();
    private static readonly Dictionary<Key, (long Offset, int Bytes, uint Crc)> Pack = [];
    private static byte* _packView;
    private static long _packSize;

    // Blob files of their own, for when the pack file cannot take one: a thread of their own writes them, 512 may wait.
    private static readonly object SpoolGate = new();
    private static readonly Queue<(string Path, byte[] Record)> Pending = new();
    private static int _pending, _sequence;
    private static Thread? _writer;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetFileSizeEx(nint file, out long size);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WriteFile(nint file, nint buffer, uint bytes, out uint written, nint overlapped);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial nint CreateFileMappingW(nint file, nint attributes, uint protect, uint sizeHigh, uint sizeLow, nint name);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial nint MapViewOfFile(nint mapping, uint access, uint offsetHigh, uint offsetLow, nuint bytes);
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool MoveFileExW(string existing, string to, uint flags);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string name);

    /// <summary>Answers the game's D3DCompile calls from the cache in <paramref name="dir"/>; throws when that cannot be.</summary>
    internal static void Install(string dir, Logger log)
    {
        _log = log;
        const string compiler = "D3DCOMPILER_47.dll";
        var module = GetModuleHandleW(compiler);
        if (module == 0) throw new InvalidOperationException($"{compiler} is not loaded yet");
        var createBlob = NativeLibrary.GetExport(module, "D3DCreateBlob");
        Directory.CreateDirectory(dir);
        if (!Writable(dir)) throw new InvalidOperationException($"the cache folder {dir} is not writable");
        _salt = Salt(module);
        _dir = dir;
        _packPath = Path.Combine(dir, "shader_pack.bin");
        LoadPack();
        // hoi4.exe calls D3DCompile through its import: from now on it reaches this instead, and what it reached before is called when a compile is needed.
        var slot = ImportSlot(NativeLibrary.GetMainProgramHandle(), compiler, "D3DCompile");
        var bound = slot == 0 ? 0 : *(nint*)slot;
        if (bound == 0) throw new InvalidOperationException("hoi4.exe's D3DCompile import is not bound yet");
        _original = (delegate* unmanaged<nint, nuint, nint, nint, nint, nint, nint, uint, uint, nint, nint, int>)bound;
        _createBlob = (delegate* unmanaged<nuint, out nint, int>)createBlob;
        _active = true;
        var detour = (nint)_detour;
        Patches.Bytes(slot, Convert.ToHexString(new ReadOnlySpan<byte>(&bound, 8)), Convert.ToHexString(new ReadOnlySpan<byte>(&detour, 8)));
    }

    /// <summary>
    /// The game's D3DCompile, as the import now points here: the breadcrumb lets the crash log name it, then the
    /// answer is looked up or compiled. Nothing may throw out of here.
    /// </summary>
    [UnmanagedCallersOnly]
    private static int Compile(nint source, nuint size, nint sourceName, nint defines, nint include, nint entryPoint, nint target, uint flags1, uint flags2, nint outCode, nint outError)
    {
        var crumb = Breadcrumb.Enter(_crumb);
        try { return Answer(source, size, sourceName, defines, include, entryPoint, target, flags1, flags2, outCode, outError); }
        finally { Breadcrumb.Leave(crumb); }
    }

    private static int Answer(nint source, nuint size, nint sourceName, nint defines, nint include, nint entryPoint, nint target, uint flags1, uint flags2, nint outCode, nint outError)
    {
        var original = _original;
        if (original == null) return unchecked((int)0x80004005); // E_FAIL, as an unbound import would
        var key = default(Key);
        var keyed = false;
        try
        {
            // A compile with an include handler may depend on more than its arguments: it is not kept.
            if (Volatile.Read(ref _active) && _createBlob != null && source != 0 && size != 0 && include == 0 && outCode != 0 && (defines == 0 || MacroCount(defines) <= MaxMacros))
            {
                key = KeyOf(_salt, new ReadOnlySpan<byte>((byte*)source, (int)size), (byte*)entryPoint, (byte*)target, flags1, flags2, defines);
                keyed = true;
                var bytes = RamLookup(key) ?? FromDisk(key);
                if (bytes != null && _createBlob((nuint)bytes.Length, out var blob) >= 0 && blob != 0)
                {
                    var buffer = BufferOf(blob);
                    if (buffer != 0)
                    {
                        bytes.AsSpan().CopyTo(new Span<byte>((byte*)buffer, bytes.Length));
                        *(nint*)outCode = blob;
                        if (outError != 0) *(nint*)outError = 0;
                        return 0;
                    }
                    Release(blob);
                }
            }
        }
        catch (Exception e) { _log.Once("the shader cache's lookup", e); }
        var hr = original(source, size, sourceName, defines, include, entryPoint, target, flags1, flags2, outCode, outError);
        if (!keyed || hr < 0 || outCode == 0 || *(nint*)outCode == 0) return hr;
        // Compiled from here on: a failure can only lose the cache entry, and must not throw (nothing would catch it here).
        try { Keep(key, *(nint*)outCode); }
        catch (Exception e) { _log.Once("the shader cache's keep", e); }
        return hr;
    }

    // ---- what a compiled shader depends on ----

    /// <summary>The macros in the list, counted up to one more than the cache handles (a nameless macro ends the list).</summary>
    private static int MacroCount(nint defines)
    {
        var count = 0;
        while (count <= MaxMacros && *(nint*)(defines + 16 * count) != 0) count++;
        return count;
    }

    /// <summary>Two hashes over the same bytes: h1 FNV-1a, h2 a mix of every byte with itself.</summary>
    internal static void Feed(ref ulong h1, ref ulong h2, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            h1 = (h1 ^ b) * StartupCaches.FnvPrime;
            h2 ^= b + 0x9E3779B97F4A7C15UL + (h2 << 6) + (h2 >> 2);
        }
    }

    /// <summary>A C string as fed: a byte saying there is one, its length, then its text.</summary>
    internal static void Feed(ref ulong h1, ref ulong h2, byte* text)
    {
        if (text == null) { Feed(ref h1, ref h2, [0]); return; }
        Feed(ref h1, ref h2, [1]);
        ulong length = (ulong)StartupCaches.CString(text).Length;
        Feed(ref h1, ref h2, new ReadOnlySpan<byte>(&length, 8));
        Feed(ref h1, ref h2, new ReadOnlySpan<byte>(text, (int)length));
    }

    /// <summary>
    /// The cache key of a compile: the compiler's build, the source, the entry point, the target, the flags and every
    /// macro of it.
    /// </summary>
    internal static Key KeyOf(ulong salt, ReadOnlySpan<byte> source, byte* entryPoint, byte* target, uint flags1, uint flags2, nint defines)
    {
        ulong h1 = 14695981039346656037, h2 = 0x517CC1B727220A95, size = (ulong)source.Length;
        int macros = 0;
        Feed(ref h1, ref h2, new ReadOnlySpan<byte>(&salt, 8));
        Feed(ref h1, ref h2, new ReadOnlySpan<byte>(&size, 8));
        Feed(ref h1, ref h2, source);
        Feed(ref h1, ref h2, entryPoint);
        Feed(ref h1, ref h2, target);
        Feed(ref h1, ref h2, new ReadOnlySpan<byte>(&flags1, 4));
        Feed(ref h1, ref h2, new ReadOnlySpan<byte>(&flags2, 4));
        if (defines != 0)
            for (; macros < MaxMacros && *(nint*)(defines + 16 * macros) != 0; macros++)
            {
                Feed(ref h1, ref h2, (byte*)*(nint*)(defines + 16 * macros));
                Feed(ref h1, ref h2, (byte*)*(nint*)(defines + 16 * macros + 8));
            }
        ulong count = (ulong)macros;
        Feed(ref h1, ref h2, new ReadOnlySpan<byte>(&count, 8));
        return new(h1, h2);
    }

    // ---- records ----

    // A record is its header (the magic, the version, the key, the payload's length and its CRC), then the payload.

    /// <summary>The payload under the key as the pack file and a blob file keep it.</summary>
    internal static byte[] Record(in Key key, ReadOnlySpan<byte> payload)
    {
        var record = new byte[HeaderBytes + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(), Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), key.H1);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), key.H2);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(24), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(28), Crc32(payload));
        payload.CopyTo(record.AsSpan(HeaderBytes));
        return record;
    }

    /// <summary>The payload length a header announces, -1 when it is not a record of this version with a whole payload.</summary>
    internal static int PayloadLength(ReadOnlySpan<byte> header) =>
        header.Length < HeaderBytes || BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != Version
        || BinaryPrimitives.ReadUInt32LittleEndian(header[24..]) is 0 or > MaxBlobBytes ? -1 : (int)BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);

    /// <summary>The key in a record's header.</summary>
    internal static Key KeyIn(ReadOnlySpan<byte> header) => new(BinaryPrimitives.ReadUInt64LittleEndian(header[8..]), BinaryPrimitives.ReadUInt64LittleEndian(header[16..]));

    /// <summary>The standard CRC-32 (zlib's) of the bytes.</summary>
    internal static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        _crcTable ??= [.. Enumerable.Range(0, 256).Select(i => { uint c = (uint)i; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; return c; })];
        uint c = 0xFFFFFFFF;
        foreach (var b in bytes) c = _crcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return ~c;
    }

    /// <summary>A blob file's name: the key's two hashes in hex.</summary>
    internal static string BlobName(in Key key) => $"{key.H1:x16}_{key.H2:x16}.dxbc";

    private static string BlobPath(in Key key) => Path.Combine(_dir, BlobName(key));

    // ---- keeping what a compile gave ----

    // ID3DBlob's vtable: QueryInterface, AddRef, Release, GetBufferPointer, GetBufferSize.
    private static nint BufferOf(nint blob) => ((delegate* unmanaged<nint, nint>)(*(nint*)(*(nint*)blob + 3 * sizeof(nint))))(blob);
    private static nuint SizeOf(nint blob) => ((delegate* unmanaged<nint, nuint>)(*(nint*)(*(nint*)blob + 4 * sizeof(nint))))(blob);
    private static void Release(nint blob) => ((delegate* unmanaged<nint, uint>)(*(nint*)(*(nint*)blob + 2 * sizeof(nint))))(blob);

    /// <summary>Keeps what a compile gave: in memory, in the pack file, or in a blob file of its own when the pack cannot take it.</summary>
    private static void Keep(in Key key, nint code)
    {
        if (*(nint*)code == 0) return;
        var buffer = BufferOf(code);
        var size = SizeOf(code);
        if (buffer == 0 || size == 0 || size > MaxBlobBytes) return;
        var bytes = new byte[size];
        new ReadOnlySpan<byte>((byte*)buffer, (int)size).CopyTo(bytes);
        RamInsert(key, bytes);
        var record = Record(key, bytes);
        lock (AppendGate) { if (PackAppend(record)) return; }
        QueueBlob(key, record);
    }

    /// <summary>The payload kept in memory under the key, or null. A use moves it to the back of the queue.</summary>
    internal static byte[]? RamLookup(in Key key)
    {
        lock (RamGate)
        {
            if (!Ram.TryGetValue(key, out var node)) return null;
            Recent.Remove(node);
            Recent.AddLast(node);
            return node.Value.Bytes;
        }
    }

    /// <summary>Keeps the payload in memory: past 512 entries or 32 MB, the one used longest ago goes.</summary>
    internal static void RamInsert(in Key key, byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxRamBytes) return;
        lock (RamGate)
        {
            if (Ram.ContainsKey(key)) return;
            while (Recent.First is { } oldest && (Ram.Count >= MaxEntries || _ramBytes + bytes.Length > MaxRamBytes))
            {
                Recent.RemoveFirst();
                Ram.Remove(oldest.Value.Key);
                _ramBytes = Math.Max(0, _ramBytes - oldest.Value.Bytes.Length);
            }
            Ram[key] = Recent.AddLast((key, bytes));
            _ramBytes += bytes.Length;
        }
    }

    // ---- the pack file and the blob files ----

    /// <summary>Maps the pack file read only, and indexes its records until the first that is not whole.</summary>
    private static void LoadPack()
    {
        var file = CreateFileW(_packPath, GenericRead, ShareAll, 0, OpenExisting, Normal, 0);
        if (file == -1) return;
        var mapping = GetFileSizeEx(file, out var size) && size > HeaderBytes && (ulong)size <= MaxPackBytes ? CreateFileMappingW(file, 0, ReadOnlyMapping, 0, 0, 0) : 0;
        var view = mapping != 0 ? MapViewOfFile(mapping, MapRead, 0, 0, 0) : 0;
        if (view == 0)
        {
            if (mapping != 0) CloseHandle(mapping);
            CloseHandle(file);
            return;
        }
        // The handles stay open for as long as the game runs: the view is read through.
        // shortcut: never let go of, one mapping per plugin load (the multiplayer mode's changes), of a file of 128 MB at most.
        _packView = (byte*)view;
        _packSize = size;
        lock (PackGate) PackIndex(new ReadOnlySpan<byte>(_packView, (int)size), Pack);
    }

    /// <summary>Indexes a pack's records: where each payload starts, its length and its CRC. A record that is not whole ends the pack.</summary>
    internal static void PackIndex(ReadOnlySpan<byte> pack, Dictionary<Key, (long Offset, int Bytes, uint Crc)> index)
    {
        for (var at = 0; at + HeaderBytes <= pack.Length;)
        {
            var header = pack.Slice(at, HeaderBytes);
            var bytes = PayloadLength(header);
            if (bytes < 0 || bytes > pack.Length - at - HeaderBytes) break;
            index[KeyIn(header)] = (at + HeaderBytes, bytes, BinaryPrimitives.ReadUInt32LittleEndian(header[28..]));
            at += HeaderBytes + bytes;
        }
    }

    /// <summary>The payload read from the pack file, or null when it is not there or its CRC does not match.</summary>
    private static byte[]? PackLookup(in Key key)
    {
        lock (PackGate)
        {
            if (_packView == null || !Pack.TryGetValue(key, out var payload) || payload.Offset + payload.Bytes > _packSize) return null;
            var bytes = new byte[payload.Bytes];
            new ReadOnlySpan<byte>(_packView + payload.Offset, payload.Bytes).CopyTo(bytes);
            return Crc32(bytes) == payload.Crc ? bytes : null;
        }
    }

    /// <summary>A payload from the pack file, else from a blob file of its own: kept in memory when found.</summary>
    private static byte[]? FromDisk(in Key key)
    {
        var bytes = PackLookup(key) ?? LoadBlob(key);
        if (bytes != null) RamInsert(key, bytes);
        return bytes;
    }

    /// <summary>A blob file of its own, from before the pack file, or from when the pack was full. A damaged one is deleted.</summary>
    private static byte[]? LoadBlob(in Key key)
    {
        var path = BlobPath(key);
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Span<byte> header = stackalloc byte[HeaderBytes];
            var length = file.ReadAtLeast(header, HeaderBytes, false) == HeaderBytes && KeyIn(header) == key ? PayloadLength(header) : -1;
            var payload = new byte[Math.Max(length, 0)];
            if (length > 0 && file.ReadAtLeast(payload, length, false) == length && Crc32(payload) == BinaryPrimitives.ReadUInt32LittleEndian(header[28..])) return payload;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>
    /// Adds the record to the end of the pack file while it stays under 128 MB, in one write: false when the pack
    /// could not take it.
    /// </summary>
    private static bool PackAppend(byte[] record)
    {
        fixed (byte* first = record)
        {
            var file = CreateFileW(_packPath, AppendData | Synchronize, ShareAll, 0, OpenAlways, Normal, 0);
            if (file == -1) return false;
            var taken = GetFileSizeEx(file, out var size) && size >= 0 && (ulong)size + (ulong)record.Length <= MaxPackBytes
                && WriteFile(file, (nint)first, (uint)record.Length, out var written, 0) && written == record.Length;
            CloseHandle(file);
            return taken;
        }
    }

    /// <summary>Queues a blob file for the writer thread: at most 512 wait, else it is left.</summary>
    // shortcut: what still waits when the game exits is lost, and it is only cache entries, so the shader is compiled once more; give the writer a drain at exit if that should never happen.
    private static void QueueBlob(in Key key, byte[] record)
    {
        if (Interlocked.Increment(ref _pending) > MaxPending) { Interlocked.Decrement(ref _pending); return; }
        lock (SpoolGate)
        {
            Pending.Enqueue((BlobPath(key), record));
            if (_writer == null || !_writer.IsAlive) { _writer = new Thread(Write) { IsBackground = true, Name = "Performance shader cache writer" }; _writer.Start(); }
            Monitor.Pulse(SpoolGate);
        }
    }

    private static void Write()
    {
        for (;;)
        {
            (string Path, byte[] Record) item;
            lock (SpoolGate)
            {
                while (Pending.Count == 0) Monitor.Wait(SpoolGate);
                item = Pending.Dequeue();
            }
            try { Commit(item.Path, item.Record); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log.Once("a shader cache file", e); }
            finally { Interlocked.Decrement(ref _pending); }
        }
    }

    /// <summary>Writes the record beside its place, then moves it there for good: never a half file in place.</summary>
    private static void Commit(string path, byte[] record)
    {
        var temporary = $"{path}.{Environment.ProcessId}.{Interlocked.Increment(ref _sequence)}.tmp_commit";
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan))
            {
                file.Write(record);
                file.Flush(true); // onto the disk before the move
            }
            MoveFileExW(temporary, path, MoveReplaceExisting | MoveWriteThrough);
        }
        finally { try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    // ---- the setup ----

    /// <summary>Whether a file can be written and removed in the folder: a probe file is made for it.</summary>
    private static bool Writable(string dir)
    {
        var probe = Path.Combine(dir, $".d3d_cache_probe.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.tmp");
        try { File.WriteAllBytes(probe, [0x44, 0x58, 0x42, 0x43]); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        finally { try { File.Delete(probe); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>
    /// The compiler's build, so that a cache made by another compiler is not used: the module's link time and size,
    /// and the Wine version under Wine.
    /// </summary>
    internal static ulong Salt(nint module)
    {
        var nt = module + *(int*)(module + 0x3C);
        var salt = StartupCaches.Fnv(StartupCaches.FnvBasis, new ReadOnlySpan<byte>((byte*)nt + 8, 4)); // IMAGE_FILE_HEADER.TimeDateStamp
        salt = StartupCaches.Fnv(salt, new ReadOnlySpan<byte>((byte*)nt + 24 + 56, 4)); // IMAGE_OPTIONAL_HEADER64.SizeOfImage
        return WineVersion() is { } wine ? StartupCaches.Fnv(salt, wine) : salt;
    }

    private static byte[]? WineVersion()
    {
        if (!NativeLibrary.TryLoad("ntdll.dll", out var ntdll) || !NativeLibrary.TryGetExport(ntdll, "wine_get_version", out var version)) return null;
        return StartupCaches.CString(((delegate* unmanaged<byte*>)version)()).ToArray();
    }

    /// <summary>
    /// Where <paramref name="module"/>'s import of <paramref name="function"/> from <paramref name="dll"/> is bound at
    /// load time, 0 when it has none.
    /// </summary>
    internal static nint ImportSlot(nint module, string dll, string function)
    {
        var nt = module + *(int*)(module + 0x3C);
        for (var descriptor = module + *(int*)(nt + 24 + 112 + 8); *(int*)(descriptor + 12) != 0; descriptor += 20) // the import directory, the second of the data directories
        {
            if (*(int*)descriptor == 0 || !Ascii((byte*)module + *(int*)(descriptor + 12)).Equals(dll, StringComparison.OrdinalIgnoreCase)) continue;
            var names = module + *(int*)descriptor; // the names, through the original thunk table
            for (var k = 0; *(long*)(names + 8 * k) != 0; k++)
                if ((*(long*)(names + 8 * k) >> 63) == 0 && Ascii((byte*)module + (int)*(long*)(names + 8 * k) + 2) == function) // past the hint: the name
                    return module + *(int*)(descriptor + 16) + 8 * k;
        }
        return 0;
    }

    private static string Ascii(byte* at)
    {
        var end = at;
        while (*end != 0) end++;
        return Encoding.ASCII.GetString(at, (int)(end - at));
    }
}
