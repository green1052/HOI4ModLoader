using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace HOI4ModLoader;

internal static unsafe partial class Perf
{
    /// <summary>
    /// The start-up file cache: what the game's files look like while it starts, remembered after the first ask. Two file
    /// queries of the main exe's imports answer from tables until the first hour ticks (<see cref="Detach"/>).
    /// </summary>
    internal static partial class Vfs
    {
        private const int AttrCapacity = 65536, AttrMax = AttrCapacity / 2, DirCapacity = 8192, DirMax = DirCapacity / 2; // powers of two, filled to at most half
        private const int MaxPathChars = 511;
        private const string Workshop = "\\steamapps\\workshop\\content\\394360\\";
        private const int GetFileExInfoStandard = 0, ErrorFileNotFound = 2, ErrorPathNotFound = 3;
        private const uint PageReadWrite = 0x04;

        /// <summary>WIN32_FILE_ATTRIBUTE_DATA: what GetFileAttributesExW tells of a file.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct FileAttributeData { public uint Attributes; public FILETIME Created, Accessed, Written; public uint SizeHigh, SizeLow; }

        /// <summary>A cached path: the hash of its spelling (0: a free slot) and where its text lies in the arena.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct PathKey { public ulong Hash; public uint Offset, Length; }

        /// <summary>A file's metadata, or the error it was not found with. A folder that was found missing is the key alone.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct AttrEntry { public PathKey Key; public FileAttributeData Data; public int Ok; public uint Error; }

        private static readonly Lock Gate = new(); // the game reads its files from several threads while it starts: looked up and added under one lock
        private static AttrEntry* _attrs; // AttrCapacity of them
        private static PathKey* _dirs; // DirCapacity of them
        private static int _attrCount, _dirCount;
        private static ushort* _text; // the paths, back to back: entries keep offsets, so it may move
        private static uint _textUsed, _textCapacity;
        private static ushort* _gameDir; // folded, ending in a backslash. Kept past Detach: a call that entered a detour before it may still be folding in it
        private static int _gameDirLength;
        private static nint _originalAttr, _originalFind, _attrCrumb, _findCrumb;
        private static nint* _slotAttr, _slotFind;
        private static int _active, _inflight;
        private static int _hits, _negativeHits, _misses, _finds; // for the log
        private static long _started;

        private static ReadOnlySpan<char> GameDir => new((char*)_gameDir, _gameDirLength);

        /// <summary>Whether the tables answer now: tells <see cref="Pacing.InstallTicks"/> that the first hour must detach them.</summary>
        internal static bool Active => Volatile.Read(ref _active) != 0;

        internal static PerfFeature Install(ref PerfState state) => Install(Loader.GameDir, ref state);

        /// <summary>With the game in <paramref name="gameDir"/>: the exe's two file queries answer from the tables until the first hour ticks.</summary>
        internal static PerfFeature Install(string gameDir, ref PerfState state)
        {
            var folded = new ushort[MaxPathChars + 1];
            int length;
            fixed (char* dir = gameDir)
            fixed (ushort* text = folded)
            {
                length = (int)Fold((ushort*)dir, text);
                if (length == 0) return 0;
                if (text[length - 1] != '\\') text[length++] = '\\';
                _gameDir = (ushort*)NativeMemory.Alloc((nuint)length * sizeof(ushort));
                new ReadOnlySpan<ushort>(text, length).CopyTo(new Span<ushort>(_gameDir, length));
            }
            _gameDirLength = length;
            _attrs = (AttrEntry*)NativeMemory.AllocZeroed(AttrCapacity, (nuint)sizeof(AttrEntry));
            _dirs = (PathKey*)NativeMemory.AllocZeroed(DirCapacity, (nuint)sizeof(PathKey));
            _attrCount = _dirCount = 0;
            _textUsed = _textCapacity = 0;
            var attrs = Import("GetFileAttributesExW");
            var finds = Import("FindFirstFileW");
            _originalAttr = Patch(_slotAttr = attrs, (nint)(delegate* unmanaged<ushort*, int, void*, int>)&GetFileAttributesExW);
            _originalFind = Patch(_slotFind = finds, (nint)(delegate* unmanaged<ushort*, void*, nint>)&FindFirstFileW);
            if (_originalAttr == 0 && _originalFind == 0)
            {
                Free();
                return 0; // the exe imports neither, or would not take the detours: nothing to answer
            }
            _attrCrumb = Crumb(_originalAttr);
            _findCrumb = Crumb(_originalFind);
            _started = Now();
            Volatile.Write(ref _active, 1);
            Patches.Record(Detach); // a failed module takes the cache back off
            Log.Info("perf: start-up file cache on");
            Pacing.InstallTicks(ref state); // the first hourly tick detaches it
            return PerfFeature.Vfs;
        }

        /// <summary>At the first hourly tick the game has read what it needs: the cache goes. Later calls do nothing.</summary>
        internal static void Detach()
        {
            if (Interlocked.Exchange(ref _active, 0) == 0) return;
            // Someone else's patch in a slot stays.
            if (_slotAttr != null && *_slotAttr == (nint)(delegate* unmanaged<ushort*, int, void*, int>)&GetFileAttributesExW) Patch(_slotAttr, _originalAttr);
            if (_slotFind != null && *_slotFind == (nint)(delegate* unmanaged<ushort*, void*, nint>)&FindFirstFileW) Patch(_slotFind, _originalFind);
            for (var waited = 0; Volatile.Read(ref _inflight) != 0 && waited < 10000; waited++) Thread.Sleep(0);
            lock (Gate) Free(); // a caller the wait gave up on still checks Active under this lock before it touches a table
            var seconds = State.QpcFrequency > 0 ? (Now() - _started) / (double)State.QpcFrequency : 0.0;
            Log.Info($"perf: start-up file cache off after {seconds:F1} s: {_hits} hits ({_negativeHits} for missing files), {_misses} misses, {_finds} folder lookups");
        }

        // ---- the import table ----

        /// <summary>The main exe's import slot of KERNEL32's (or of a file api set's) <paramref name="function"/>, or null: the exe does not import it.</summary>
        internal static nint* Import(string function)
        {
            var @base = GetModuleHandleW(null!);
            var directory = *(int*)(@base + *(int*)(@base + 0x3C) + 24 + 112 + 8); // OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT]
            if (directory == 0) return null;
            for (var import = @base + directory; *(int*)(import + 12) != 0; import += 20)
            {
                var dll = Marshal.PtrToStringAnsi(@base + *(int*)(import + 12));
                if (dll == null || (!string.Equals(dll, "KERNEL32.dll", StringComparison.OrdinalIgnoreCase) && !dll.StartsWith("api-ms-win-core-file-", StringComparison.OrdinalIgnoreCase))) continue;
                if (*(int*)import == 0) continue; // no OriginalFirstThunk: the loader wrote addresses over the names, nothing left to compare
                var slots = (nint*)(@base + *(int*)(import + 16)); // FirstThunk
                for (var name = (ulong*)(@base + *(int*)import); *name != 0; name++, slots++) // OriginalFirstThunk, beside the slots
                {
                    if ((*name & 0x8000000000000000) != 0) continue; // by ordinal
                    if (Marshal.PtrToStringAnsi(@base + (int)*name + 2) == function) return slots; // past the hint
                }
            }
            return null;
        }

        /// <summary>Points <paramref name="slot"/> at <paramref name="value"/>: what it held. 0 when it would not: the import table is read-only, the protection comes off for the write only.</summary>
        private static nint Patch(nint* slot, nint value)
        {
            if (slot == null || !VirtualProtect((nint)slot, sizeof(nint), PageReadWrite, out var old)) return 0;
            var previous = *slot;
            *slot = value;
            _ = VirtualProtect((nint)slot, sizeof(nint), old, out _);
            return previous;
        }

        // ---- the paths ----

        /// <summary>The path as one spelling: forward slashes to backslashes, doubled ones single, the ASCII letters lower case. Its length, or 0 for one too long to keep.</summary>
        internal static uint Fold(ushort* path, ushort* output)
        {
            uint length = 0;
            ushort previous = 0;
            for (var c = *path; c != 0 && length < MaxPathChars; c = *++path)
            {
                if (c == '/') c = '\\';
                if (c == '\\' && previous == '\\') continue;
                output[length++] = previous = (ushort)(c is >= 'A' and <= 'Z' ? c + 0x20 : c);
            }
            output[length] = 0;
            return *path != 0 ? 0 : length;
        }

        /// <summary>0 when the disk must answer: too long, our own folder, outside the game and the workshop, or relative with "..". Else the folded path's length.</summary>
        internal static uint Normalize(ReadOnlySpan<char> gameDir, ushort* path, ushort* output)
        {
            var length = Fold(path, output);
            if (length == 0) return 0;
            var text = new ReadOnlySpan<char>((char*)output, (int)length);
            if (text.Contains("hoi4modloader", StringComparison.Ordinal)) return 0;
            if (length > 1 && output[1] == ':') // absolute
            {
                if (!text.StartsWith(gameDir) && !text.Contains(Workshop, StringComparison.Ordinal)) return 0;
            }
            else if (text.Contains("..", StringComparison.Ordinal)) return 0;
            return length;
        }

        private static ulong HashPath(ushort* path, uint length)
        {
            var hash = 14695981039346656037UL; // FNV-1a over the characters
            for (var i = 0u; i < length; i++)
            {
                hash ^= path[i];
                hash *= 1099511628211;
            }
            return hash != 0 ? hash : 1;
        }

        // ---- the tables. All under the lock. ----

        /// <summary>The entry for this path, or null with <paramref name="freeSlot"/> the first empty slot met on the way.</summary>
        private static PathKey* Probe(PathKey* table, nint width, int capacity, ulong hash, ushort* path, uint length, out uint freeSlot)
        {
            freeSlot = 0;
            var at = (byte*)table + (nint)(Caches.Mix64(hash) & (ulong)(capacity - 1)) * width;
            var end = (byte*)table + (nint)capacity * width;
            for (; ; )
            {
                var key = (PathKey*)at;
                if (key->Hash == 0)
                {
                    freeSlot = (uint)((at - (byte*)table) / width);
                    return null;
                }
                if (key->Hash == hash && key->Length == length && new ReadOnlySpan<ushort>(_text + key->Offset, (int)length).SequenceEqual(new ReadOnlySpan<ushort>(path, (int)length))) return key;
                if ((at += width) == end) at = (byte*)table;
            }
        }

        /// <summary><paramref name="length"/> characters copied into the arena: their offset.</summary>
        private static uint Copy(ushort* text, uint length)
        {
            var needed = _textUsed + length;
            var capacity = _textCapacity != 0 ? _textCapacity : 8192u;
            var offset = _textUsed;
            if (needed > _textCapacity)
            {
                while (capacity < needed) capacity *= 2;
                _text = (ushort*)NativeMemory.Realloc(_text, (nuint)capacity * sizeof(ushort));
                _textCapacity = capacity;
            }
            new ReadOnlySpan<ushort>(text, (int)length).CopyTo(new Span<ushort>(_text + offset, (int)length));
            _textUsed = needed;
            return offset;
        }

        /// <summary>A new entry for this path, or null when it is there already.</summary>
        private static PathKey* Store(PathKey* table, nint width, int capacity, ulong hash, ushort* path, uint length)
        {
            var offset = Copy(path, length);
            if (Probe(table, width, capacity, hash, path, length, out var slot) != null) return null;
            var key = (PathKey*)((byte*)table + (nint)slot * width);
            key->Offset = offset;
            key->Length = length;
            key->Hash = hash; // last: from here on the slot is taken
            return key;
        }

        private static void Free()
        {
            NativeMemory.Free(_attrs);
            NativeMemory.Free(_dirs);
            NativeMemory.Free(_text);
            _attrs = null;
            _dirs = null;
            _text = null;
            _textUsed = _textCapacity = 0;
        }

        // ---- the hooks: the game calls these through its import table as native code ----

        // A hit answers from the table: the file's data, or the error it was not found with.
        [UnmanagedCallersOnly]
        private static int GetFileAttributesExW(ushort* name, int level, void* information)
        {
            var original = (delegate* unmanaged<ushort*, int, void*, int>)_originalAttr;
            var path = stackalloc ushort[MaxPathChars + 1];
            var crumb = Breadcrumb.Enter(_attrCrumb);
            try
            {
                if (level != GetFileExInfoStandard || information == null || name == null) return original(name, level, information);
                var length = Normalize(GameDir, name, path);
                if (length == 0) return original(name, level, information);
                var hash = HashPath(path, length);
                Interlocked.Increment(ref _inflight);
                try
                {
                    AttrEntry* entry;
                    FileAttributeData data = default;
                    var ok = 0;
                    var error = 0u;
                    lock (Gate)
                    {
                        entry = Active ? (AttrEntry*)Probe((PathKey*)_attrs, sizeof(AttrEntry), AttrCapacity, hash, path, length, out _) : null;
                        if (entry != null) { data = entry->Data; ok = entry->Ok; error = entry->Error; } // copied here: the table may be freed after the lock
                    }
                    if (entry != null)
                    {
                        if (ok != 0)
                        {
                            Interlocked.Increment(ref _hits);
                            *(FileAttributeData*)information = data;
                            return 1;
                        }
                        Interlocked.Increment(ref _negativeHits);
                        SetLastError(error);
                        return 0;
                    }
                    Interlocked.Increment(ref _misses);
                    var result = original(name, level, information);
                    error = GetLastError();
                    // Only a file's data and a clear "not found" are kept: never a sharing violation, an access denied or the like,
                    // which the next ask may not get.
                    if (result != 0 || error is ErrorFileNotFound or ErrorPathNotFound)
                        lock (Gate)
                        {
                            var key = Active && _attrCount < AttrMax ? Store((PathKey*)_attrs, sizeof(AttrEntry), AttrCapacity, hash, path, length) : null;
                            if (key != null)
                            {
                                entry = (AttrEntry*)key;
                                entry->Ok = result;
                                entry->Error = result != 0 ? 0 : error;
                                if (result != 0) entry->Data = *(FileAttributeData*)information;
                                _attrCount++;
                            }
                        }
                    SetLastError(error); // the original's last error, whatever the table needed to grow
                    return result;
                }
                finally { Interlocked.Decrement(ref _inflight); }
            }
            catch (Exception e) { Log.Once("perf: file attributes", e); return original(name, level, information); } // asking twice is harmless
            finally { Breadcrumb.Leave(crumb); }
        }

        // A folder that was missing stays missing: FindFirstFileW in it fails at once, as far as this cache goes.
        [UnmanagedCallersOnly]
        private static nint FindFirstFileW(ushort* name, void* data)
        {
            var original = (delegate* unmanaged<ushort*, void*, nint>)_originalFind;
            var path = stackalloc ushort[MaxPathChars + 1];
            var ran = false; // whether the disk answered: then its handle is the game's, once
            nint result = 0;
            var error = 0u;
            var crumb = Breadcrumb.Enter(_findCrumb);
            try
            {
                var length = Active && name != null ? Normalize(GameDir, name, path) : 0;
                if (length == 0) return original(name, data);
                uint parent;
                for (parent = length; parent > 0 && path[parent - 1] != '\\'; parent--) { }
                if (parent < 2) return original(name, data); // nothing before the last backslash: no folder to remember
                var hash = HashPath(path, parent);
                Interlocked.Increment(ref _finds);
                Interlocked.Increment(ref _inflight);
                try
                {
                    bool missing;
                    lock (Gate) missing = Active && Probe(_dirs, sizeof(PathKey), DirCapacity, hash, path, parent, out _) != null;
                    if (missing)
                    {
                        SetLastError(ErrorPathNotFound);
                        return -1;
                    }
                    result = original(name, data);
                    ran = true;
                    error = GetLastError();
                    if (result == -1 && error == ErrorPathNotFound)
                    {
                        lock (Gate)
                            if (Active && _dirCount < DirMax && Store(_dirs, sizeof(PathKey), DirCapacity, hash, path, parent) != null) _dirCount++;
                    }
                    SetLastError(error);
                    return result;
                }
                finally { Interlocked.Decrement(ref _inflight); }
            }
            catch (Exception e)
            {
                Log.Once("perf: folder lookups", e);
                if (!ran) return original(name, data); // the disk was not asked yet
                SetLastError(error);
                return result;
            }
            finally { Breadcrumb.Leave(crumb); }
        }

        [LibraryImport("kernel32.dll")]
        [SuppressGCTransition]
        private static partial uint GetLastError();

        [LibraryImport("kernel32.dll")]
        [SuppressGCTransition]
        private static partial void SetLastError(uint error);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool VirtualProtect(nint address, nint size, uint newProtect, out uint oldProtect);
    }
}
