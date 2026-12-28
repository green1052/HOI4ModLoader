using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;

namespace Performance;

/// <summary>
/// While the game loads, PhysFS asks Windows for the attributes of most files it looks for, in every folder of the
/// game, the workshop and the mods, and most of them are not there. One listing of a folder is kept, and a file known
/// to be missing from it, or from a parent folder that is not there, is answered without the disk. Only the game's,
/// the workshop's and the user folder's game files are kept, nothing the game writes. The table is let go of at the
/// game's first hourly tick, after 180 seconds, or as soon as a save is looked at; the import only passes the calls
/// on from then on.
/// </summary>
internal sealed unsafe partial class VfsCache
{
    internal readonly record struct Settings(bool Cache, bool SeqReadHint, bool FindFirstAccel);

    /// <summary>Which paths are kept: those under the game's folder, and those with the workshop's, the mods' or the user folder's marker in them.</summary>
    internal sealed record Policy(byte[] GameDir, byte[] Workshop, byte[] UserMod, byte[] UserRoot, bool ReadonlyDds);

    internal const uint FileNotFound = 2, PathNotFound = 3;
    private const int ShardCount = 64, MostPath = 1000;
    private const uint ReparsePoint = 0x400, Directory = 0x10;
    private const ulong ReclaimAfterMs = 180_000;

    /// <summary>What a listing tells of a file: its attributes, its size and its three times.</summary>
    internal struct Entry
    {
        internal uint Attributes;
        internal long Size, Created, Accessed, Written;
    }

    /// <summary>A folder's listing: whether the folder is there, and its files by their names in small letters.</summary>
    private sealed class Folder(byte[] path)
    {
        internal readonly byte[] Path = path;
        internal bool Exists, Collision;
        internal uint Error;
        internal readonly Dictionary<ulong, List<(byte[] Name, Entry Entry)>> Files = [];
    }

    private sealed class Shard
    {
        internal readonly Lock Gate = new();
        internal ulong Epoch;
        internal readonly Dictionary<ulong, List<Folder>> Folders = [];
    }

    /// <summary>A lookup's outcome: the table does not know (the disk is asked), the file is there, or it is known to be missing.</summary>
    private enum Found : byte { Miss, Hit, Missing }

    private static readonly byte[][] DeniedWords = [.. new[] { "playsets", "pdx_settings", "flagfiles", "settings.txt", "shader_cache", "dlc_load.json", "dlc_signature", "continue_game.json" }.Select(Encoding.ASCII.GetBytes)];

    private readonly Shard[] _shards = [.. Enumerable.Range(0, ShardCount).Select(_ => new Shard())];
    private Policy _policy = new([], [], [], [], false);
    private int _done;

    // The import of GetFileAttributesExW: the table behind it, what the slot held, whether loading is over for it, and when it was taken.
    private static VfsCache? _cache;
    private static delegate* unmanaged<nint, int, nint, int> _attributes;
    private static int _attributesDone;
    private static ulong _installed;

    private static readonly delegate* unmanaged<uint, void> SetError = NativeLibrary.TryLoad("kernel32.dll", out var kernel) && NativeLibrary.TryGetExport(kernel, "SetLastError", out var at) ? (delegate* unmanaged<uint, void>)at : null;

    /// <summary>The error a failed call gives the game.</summary>
    internal static void Fail(uint error) => SetError(error);

    /// <summary>A folder listing in Windows' newer form: basic information, and a large fetch (a folder read in fewer calls). An invalid handle when it fails.</summary>
    internal static nint ListFolder(ushort* pattern, void* data) => FindFirstFileExW(pattern, 1, (byte*)data, 0, null, 2);

    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial nint FindFirstFileExW(ushort* pattern, int level, byte* data, int search, ushort* filter, uint flags);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FindNextFileW(nint handle, byte* data);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FindClose(nint handle);

    /// <summary>
    /// Installs the table and, with it, each on its own, the sequential read hint and the folder listings' import
    /// that need it. What fails is logged and off.
    /// </summary>
    internal static void Install(Settings settings, Logger log)
    {
        var cache = settings.Cache ? new VfsCache() : null;
        var on = new List<string>();
        if (cache != null)
            Part.Try(log, "the loading file table", () => { cache.Keep(ForGame(Loader.GameDir)); cache.Hook(); on.Add("file table"); });
        if (cache != null && settings.SeqReadHint)
            Part.Try(log, "the sequential read hint", () => { SeqReadHint.Install(cache); on.Add("sequential reads"); });
        if (cache != null && settings.FindFirstAccel)
            Part.Try(log, "the folder listings", () => { FindFirstAccel.Install(cache); on.Add("folder listings"); });
        log.Info($"startup files: {(on.Count > 0 ? string.Join(", ", on) : "nothing to do with these settings")}");
        // The first hourly tick ends the loading. One listener is told of the ticks, the frames': it stays, and this runs after it.
        var ticked = TaskThreads.HourlyTicked;
        TaskThreads.HourlyTicked = (started, ended) => { ticked?.Invoke(started, ended); cache?.Reclaim(); };
    }

    /// <summary>The policy of the running game: its folder, the workshop's and the user's markers; readonly .dds are kept.</summary>
    internal static Policy ForGame(string gameDir) =>
        new(FolderKey(Encoding.UTF8.GetBytes(gameDir)), NormalizePath("\\workshop\\content\\394360\\"u8), NormalizePath("\\hearts of iron iv\\mod\\"u8), FolderKey("\\hearts of iron iv\\"u8), ReadonlyDds: true);

    // ---- paths ----

    /// <summary>The path with backslashes, repeated ones collapsed, and ASCII letters in small letters.</summary>
    internal static byte[] NormalizePath(ReadOnlySpan<byte> path)
    {
        var result = new byte[path.Length];
        var n = 0;
        var separator = false;
        foreach (var raw in path)
        {
            var c = raw == (byte)'/' ? (byte)'\\' : raw;
            if (c == (byte)'\\')
            {
                if (separator) continue;
                separator = true;
            }
            else
            {
                separator = false;
                if (c is >= (byte)'A' and <= (byte)'Z') c += 32;
            }
            result[n++] = c;
        }
        return result[..n];
    }

    /// <summary><see cref="NormalizePath"/> of a folder, ending in a backslash.</summary>
    private static byte[] FolderKey(ReadOnlySpan<byte> path)
    {
        var normalized = NormalizePath(path);
        return normalized.Length > 0 && normalized[^1] == (byte)'\\' ? normalized : [.. normalized, (byte)'\\'];
    }

    /// <summary>
    /// The Windows path as plain ASCII bytes: false when it has a character outside them or a control character, or
    /// is 1000 characters or more, so the table does not look at it.
    /// </summary>
    internal static bool Ascii(ushort* path, Span<byte> into, out int length)
    {
        length = 0;
        for (var p = path; *p != 0; p++)
        {
            if (*p >= 0x80 || *p < 0x20 || length >= MostPath) return false;
            into[length++] = (byte)*p;
        }
        return true;
    }

    /// <summary>Whether a Windows path has a <c>save games</c> folder in it, whatever its case.</summary>
    internal static bool MentionsSaves(ushort* path)
    {
        if (path == null) return false;
        const string needle = "save games";
        for (var p = path; *p != 0; p++)
        {
            if (*p is not ((ushort)'\\' or (ushort)'/')) continue;
            var q = p + 1;
            var k = 0;
            for (; k < needle.Length && *q != 0; k++, q++)
            {
                var c = *q is >= (ushort)'A' and <= (ushort)'Z' ? (ushort)(*q + 32) : *q;
                if (c != needle[k]) break;
            }
            if (k == needle.Length && *q is (ushort)'\\' or (ushort)'/' or 0) return true;
        }
        return false;
    }

    /// <summary>
    /// The path as the table knows it: <paramref name="lower"/> in small letters with backslashes, <paramref name="same"/>
    /// as it was with backslashes, and of it the folder and the file's name. False for a path the table keeps nothing of:
    /// a relative or short one, one with a wildcard, a parent folder or a drive in the middle, one of a file the game
    /// writes, or one outside the game's, the workshop's and the user folder's game files.
    /// </summary>
    private bool Normalize(ReadOnlySpan<byte> path, Span<byte> lower, Span<byte> same, out int length, out int folderLength)
    {
        length = folderLength = 0;
        var lastSeparator = 0;
        var lastDot = 0;
        var separator = false;
        foreach (var raw in path)
        {
            if (raw >= 0x80 || raw < 0x20 || raw is (byte)'*' or (byte)'?' or (byte)'~' || raw == (byte)':' && length != 1) return false;
            var c = raw;
            var lc = c;
            if (raw is (byte)'/' or (byte)'\\')
            {
                if (separator) continue;
                c = lc = (byte)'\\';
                separator = true;
                lastSeparator = length;
            }
            else
            {
                separator = false;
                if (lc is >= (byte)'A' and <= (byte)'Z') lc += 32;
                else if (lc == (byte)'.') lastDot = length;
            }
            if (length >= MostPath) return false;
            same[length] = c;
            lower[length++] = lc;
        }
        while (length > 3 && lower[length - 1] == (byte)'\\') length--;
        if (length < 4 || lower[0] is not (>= (byte)'a' and <= (byte)'z') || lower[1] != (byte)':' || lower[2] != (byte)'\\') return false;
        if (lastSeparator >= length)
        {
            var back = lower[..length].LastIndexOf((byte)'\\');
            if (back <= 2) return false;
            lastSeparator = back;
        }
        if (lastSeparator <= 2) return false;

        var whole = lower[..length];
        var name = lower[(lastSeparator + 1)..length];
        if (name.Length == 0 || name[^1] is (byte)'.' or (byte)' ') return false;
        if (lastDot > lastSeparator && lastDot + 1 < length && DeniedExtension(lower[(lastDot + 1)..length], _policy.ReadonlyDds)) return false;
        for (var segment = 3; segment < length;)
        {
            var end = segment;
            while (end < length && lower[end] != (byte)'\\') end++;
            if (DeniedSegment(lower[segment..end])) return false;
            segment = end + 1;
        }
        if (DeniedKeyword(lower[3..length])) return false;

        var allowed = _policy.GameDir.Length > 0 && whole.StartsWith(_policy.GameDir);
        if (!allowed && (Has(whole, _policy.Workshop) || Has(whole, _policy.UserMod))) allowed = true;
        if (!allowed)
        {
            var root = whole.IndexOf(_policy.UserRoot);
            if (root >= 0) allowed = AllowedUserFolder(whole[(root + _policy.UserRoot.Length)..]);
        }
        if (!allowed) return false;
        folderLength = lastSeparator;
        return true;
    }

    private static bool Has(ReadOnlySpan<byte> path, ReadOnlySpan<byte> part) => part.Length > 0 && path.IndexOf(part) >= 0;

    /// <summary>File types the game writes or rewrites, so their old attributes may lie: saves, logs, settings, caches, dumps.</summary>
    internal static bool DeniedExtension(ReadOnlySpan<byte> extension, bool readonlyDds) => extension.SequenceEqual("v3"u8)
        || extension.SequenceEqual("cso"u8) || extension.SequenceEqual("ck3"u8) || !readonlyDds && extension.SequenceEqual("dds"u8)
        || extension.SequenceEqual("eu4"u8) || extension.SequenceEqual("eu5"u8) || extension.SequenceEqual("fnt"u8) || extension.SequenceEqual("fxc"u8)
        || extension.SequenceEqual("log"u8) || extension.SequenceEqual("otf"u8) || extension.SequenceEqual("spv"u8) || extension.SequenceEqual("sav"u8)
        || extension.SequenceEqual("ttf"u8) || extension.SequenceEqual("tmp"u8) || extension.SequenceEqual("dxbc"u8) || extension.SequenceEqual("hoi4"u8)
        || extension.SequenceEqual("json"u8) || extension.SequenceEqual("rome"u8) || extension.SequenceEqual("cache"u8) || extension.SequenceEqual("sqlite"u8);

    /// <summary>Folders whose contents change while the game runs, and any path that goes up or stays.</summary>
    internal static bool DeniedSegment(ReadOnlySpan<byte> segment)
    {
        if (segment.Length == 0) return false;
        if (segment[0] == (byte)'.') return segment.Length == 1 || segment[1] == (byte)'.';
        return segment.SequenceEqual("cache"u8) || segment.SequenceEqual("crashes"u8) || segment.SequenceEqual("dumps"u8) || segment.SequenceEqual("fonts"u8)
            || segment.SequenceEqual("logs"u8) || segment.SequenceEqual("plugins"u8) || segment.SequenceEqual("playsets"u8) || segment.SequenceEqual("pops_filestorage"u8)
            || segment.SequenceEqual("pdx_online_assets"u8) || segment.SequenceEqual("save games"u8) || segment.SequenceEqual("shadercache"u8)
            || segment.SequenceEqual("screenshots"u8) || segment.SequenceEqual("shader_cache"u8);
    }

    /// <summary>Files and folders in the path's text (not as whole folders) that the game rewrites.</summary>
    internal static bool DeniedKeyword(ReadOnlySpan<byte> path)
    {
        if (path.Length < 8) return false;
        foreach (var word in DeniedWords)
            if (path.IndexOf(word) >= 0) return true;
        return false;
    }

    /// <summary>What may be kept under the user folder: only the game's own files, by their top folder.</summary>
    internal static bool AllowedUserFolder(ReadOnlySpan<byte> sub) => sub.StartsWith("common\\"u8) || sub.StartsWith("customizable_localization\\"u8)
        || sub.StartsWith("decisions\\"u8) || sub.StartsWith("dlc\\"u8) || sub.StartsWith("events\\"u8) || sub.StartsWith("history\\"u8) || sub.StartsWith("hints\\"u8)
        || sub.StartsWith("interface\\"u8) || sub.StartsWith("localisation\\"u8) || sub.StartsWith("loadingscreens\\"u8) || sub.StartsWith("mod\\"u8)
        || sub.StartsWith("missions\\"u8) || sub.StartsWith("music\\"u8) || sub.StartsWith("sound\\"u8) || sub.StartsWith("scripted_effects\\"u8)
        || sub.StartsWith("scripted_triggers\\"u8) || sub.StartsWith("tutorial\\"u8);

    /// <summary>The table a folder's path belongs to: 64 of them, so the loading workers rarely share one.</summary>
    internal static int ShardOf(ReadOnlySpan<byte> path)
    {
        var h = StartupCaches.Fnv(StartupCaches.FnvBasis, path);
        return (int)((h ^ (h >> 16)) & (ShardCount - 1));
    }

    // ---- the table ----

    /// <summary>
    /// Whether a path is one the table keeps (its form is settled), whatever is on the disk.
    /// </summary>
    internal bool Keeps(ReadOnlySpan<byte> path)
    {
        Span<byte> lower = stackalloc byte[MostPath], same = stackalloc byte[MostPath];
        return Normalize(path, lower, same, out _, out _);
    }

    /// <summary>Keeps the paths of the policy from now on, forgetting what was kept.</summary>
    internal void Keep(Policy policy)
    {
        Clear();
        _policy = policy;
        Volatile.Write(ref _done, 0);
    }

    /// <summary>Whether loading is over and the table is let go of.</summary>
    internal bool Done => Volatile.Read(ref _done) != 0;

    /// <summary>Loading is over: nothing is kept from now on, and the two imports that needed the table pass their calls on.</summary>
    internal void Reclaim()
    {
        Volatile.Write(ref _attributesDone, 1);
        SeqReadHint.Stop();
        FindFirstAccel.Stop();
        if (Interlocked.Exchange(ref _done, 1) != 0) return;
        Clear();
    }

    private void Clear()
    {
        foreach (var shard in _shards)
            lock (shard.Gate)
            {
                shard.Epoch++;
                shard.Folders.Clear();
            }
    }

    /// <summary>
    /// The attributes of the file, as GetFileAttributesExW gives them. False when the table does not know (the disk is
    /// asked); otherwise <paramref name="error"/> is 0 with the attributes filled in, or the error of a file known to be missing.
    /// </summary>
    internal bool TryAttributes(ReadOnlySpan<byte> path, byte* information, out uint error)
    {
        error = FileNotFound;
        if (information == null) return false;
        var found = Look(path, out var entry, out error);
        if (found == Found.Miss) return false;
        if (found == Found.Missing) return true;
        *(uint*)information = entry.Attributes;
        *(long*)(information + 4) = entry.Created;
        *(long*)(information + 12) = entry.Accessed;
        *(long*)(information + 20) = entry.Written;
        var size = (entry.Attributes & Directory) != 0 || entry.Size <= 0 ? 0UL : (ulong)entry.Size;
        *(uint*)(information + 28) = (uint)(size >> 32);
        *(uint*)(information + 32) = (uint)size;
        error = 0;
        return true;
    }

    /// <summary>Whether a file the game is about to open for reading is known to be missing, with the error to give.</summary>
    internal bool KnownMissing(ushort* path, out uint error)
    {
        error = FileNotFound;
        Span<byte> ascii = stackalloc byte[MostPath];
        if (path == null || Done || !Ascii(path, ascii, out var length) || length < 4) return false;
        return Look(ascii[..length], out _, out error) == Found.Missing;
    }

    /// <summary>Whether the folder of a listing pattern (<c>folder\*</c>) is known to be missing, with the error to give.</summary>
    internal bool KnownMissingFolder(ushort* pattern, out uint error)
    {
        error = PathNotFound;
        Span<byte> ascii = stackalloc byte[MostPath];
        if (pattern == null || Done || !Ascii(pattern, ascii, out var length)) return false;
        if (length < 6 || ascii[length - 1] != (byte)'*' || ascii[length - 2] is not ((byte)'\\' or (byte)'/')) return false;
        length -= 2;
        while (length > 3 && ascii[length - 1] is ((byte)'\\' or (byte)'/')) length--;
        if (length < 4) return false;
        return Look(ascii[..length], out _, out _) == Found.Missing;
    }

    /// <summary>The game is about to change a file: its folder, and every folder above it, is forgotten.</summary>
    internal void Forget(ushort* path)
    {
        Span<byte> ascii = stackalloc byte[MostPath], lower = stackalloc byte[MostPath], same = stackalloc byte[MostPath];
        if (path == null || Done || !Ascii(path, ascii, out var length) || length < 4) return;
        if (!Normalize(ascii[..length], lower, same, out length, out var folderLength)) return;
        Forget(lower[..length]);
        Forget(lower[..folderLength]);
        for (var cut = folderLength; cut > 3;)
        {
            var slash = lower[..cut].LastIndexOf((byte)'\\');
            if (slash <= 2) break;
            Forget(lower[..slash]);
            cut = slash;
        }
    }

    private void Forget(ReadOnlySpan<byte> key)
    {
        var shard = _shards[ShardOf(key)];
        lock (shard.Gate)
        {
            if (Done) return;
            shard.Epoch++;
            if (shard.Folders.TryGetValue(StartupCaches.Fnv(StartupCaches.FnvBasis, key), out var folders))
                for (var i = folders.Count - 1; i >= 0; i--)
                    if (folders[i].Path.AsSpan().SequenceEqual(key)) folders.RemoveAt(i);
        }
    }

    /// <summary>
    /// Looks a path up: a folder already listed answers at once; a parent folder known not to be there, or known not to
    /// hold the folder below it, answers for it; otherwise the folder is listed once and kept.
    /// </summary>
    private Found Look(ReadOnlySpan<byte> path, out Entry entry, out uint error)
    {
        entry = default;
        error = FileNotFound;
        if (Done) return Found.Miss;
        Span<byte> lower = stackalloc byte[MostPath], same = stackalloc byte[MostPath];
        if (!Normalize(path, lower, same, out var length, out var folderLength)) return Found.Miss;
        var whole = lower[..length];
        var folder = whole[..folderLength];
        var shard = _shards[ShardOf(folder)];
        ulong epoch;
        lock (shard.Gate)
        {
            if (Done) return Found.Miss;
            if (Listed(shard, folder, out var listed)) return Answer(listed, whole, folderLength, out entry, out error);
            epoch = shard.Epoch;
        }

        // The folders above it: the first one that is listed says whether this one can be there.
        for (var cut = folderLength; cut > 3;)
        {
            var slash = folder[..cut].LastIndexOf((byte)'\\');
            if (slash <= 2) break;
            var above = _shards[ShardOf(folder[..slash])];
            lock (above.Gate)
            {
                if (Done) return Found.Miss;
                if (!Listed(above, folder[..slash], out var parent)) { cut = slash; continue; }
                if (!parent.Collision && (!parent.Exists || cut - slash - 1 > 0 && !Holds(parent, folder[(slash + 1)..cut])))
                {
                    error = PathNotFound;
                    return Found.Missing;
                }
                break;
            }
        }

        var scanned = List(same[..folderLength], out var keepable);
        if (!keepable || scanned == null) return Found.Miss;
        lock (shard.Gate)
        {
            if (Done || shard.Epoch != epoch) return Found.Miss;
            if (!shard.Folders.TryGetValue(StartupCaches.Fnv(StartupCaches.FnvBasis, folder), out var folders)) shard.Folders[StartupCaches.Fnv(StartupCaches.FnvBasis, folder)] = folders = [];
            Folder? kept = null;
            foreach (var f in folders)
                if (f.Path.AsSpan().SequenceEqual(folder))
                {
                    kept = f;
                    break;
                }
            if (kept == null) folders.Add(kept = scanned);
            return Answer(kept, whole, folderLength, out entry, out error);
        }
    }

    private static bool Listed(Shard shard, ReadOnlySpan<byte> path, out Folder folder)
    {
        folder = null!;
        if (!shard.Folders.TryGetValue(StartupCaches.Fnv(StartupCaches.FnvBasis, path), out var folders)) return false;
        foreach (var f in folders)
            if (f.Path.AsSpan().SequenceEqual(path))
            {
                folder = f;
                return true;
            }
        return false;
    }

    private static Found Answer(Folder folder, ReadOnlySpan<byte> whole, int folderLength, out Entry entry, out uint error)
    {
        entry = default;
        error = FileNotFound;
        if (folder.Collision) return Found.Miss;
        if (!folder.Exists)
        {
            error = folder.Error;
            return Found.Missing;
        }
        if (!Holds(folder, whole[(folderLength + 1)..], out var found)) return Found.Missing;
        if ((found.Attributes & ReparsePoint) != 0) return Found.Miss;
        entry = found;
        error = 0;
        return Found.Hit;
    }

    private static bool Holds(Folder folder, ReadOnlySpan<byte> name) => Holds(folder, name, out _);

    private static bool Holds(Folder folder, ReadOnlySpan<byte> name, out Entry entry)
    {
        entry = default;
        if (!folder.Files.TryGetValue(StartupCaches.Fnv(StartupCaches.FnvBasis, name), out var files)) return false;
        foreach (var f in files)
            if (f.Name.AsSpan().SequenceEqual(name))
            {
                entry = f.Entry;
                return true;
            }
        return false;
    }

    /// <summary>
    /// Lists a folder once: its files by their names in small letters. Null when the listing is not worth keeping (a
    /// folder that cannot be looked into); a folder that is not there is kept as that.
    /// </summary>
    private Folder? List(ReadOnlySpan<byte> folderSame, out bool keepable)
    {
        keepable = false;
        if (folderSame.Length + 3 >= 1030) return null;
        var pattern = stackalloc ushort[folderSame.Length + 3];
        for (var i = 0; i < folderSame.Length; i++) pattern[i] = folderSame[i];
        pattern[folderSame.Length] = (byte)'\\';
        pattern[folderSame.Length + 1] = (byte)'*';
        pattern[folderSame.Length + 2] = 0;
        byte* data = stackalloc byte[592]; // WIN32_FIND_DATAW: its attributes, times and size, then the name at +44
        var handle = ListFolder(pattern, data);
        if (handle == -1)
        {
            var error = (uint)Marshal.GetLastPInvokeError();
            if (error != FileNotFound && error != PathNotFound) return null;
            keepable = true;
            return new Folder(NormalizePath(folderSame)) { Exists = false, Error = error };
        }
        var folder = new Folder(NormalizePath(folderSame)) { Exists = true };
        Span<byte> small = stackalloc byte[260];
        do
        {
            var name = (ushort*)(data + 44);
            if (name[0] == (byte)'.' && (name[1] == 0 || name[1] == (byte)'.' && name[2] == 0)) continue;
            var length = 0;
            var plain = true;
            var tooLong = false;
            for (var p = name; *p != 0; p++)
            {
                if (*p >= 0x80) { plain = false; break; }
                if (length >= 259) { tooLong = true; break; }
                small[length++] = *p is >= (ushort)'A' and <= (ushort)'Z' ? (byte)(*p + 32) : (byte)*p;
            }
            if (tooLong) { folder.Collision = true; continue; }
            if (!plain || length == 0) continue;
            var key = small[..length].ToArray();
            var entry = new Entry
            {
                Attributes = *(uint*)data, Size = (long)(*(uint*)(data + 28)) << 32 | *(uint*)(data + 32),
                Created = *(long*)(data + 4), Accessed = *(long*)(data + 12), Written = *(long*)(data + 20),
            };
            if (!folder.Files.TryGetValue(StartupCaches.Fnv(StartupCaches.FnvBasis, key), out var files)) folder.Files[StartupCaches.Fnv(StartupCaches.FnvBasis, key)] = files = [];
            else if (files.Any(f => f.Name.AsSpan().SequenceEqual(key))) folder.Collision = true;
            files.Add((key, entry));
        } while (FindNextFileW(handle, data));
        FindClose(handle);
        keepable = true;
        return folder;
    }

    // ---- the game's import of GetFileAttributesExW ----

    private void Hook()
    {
        _cache = this;
        Volatile.Write(ref _attributesDone, Done ? 1 : 0);
        _installed = Kernel.GetTickCount64();
        if (_attributes != null) return;
        var slots = Imports("kernel32.dll", "GetFileAttributesExW");
        _attributes = (delegate* unmanaged<nint, int, nint, int>)slots[0].Held;
        foreach (var (slot, _) in slots) Point(slot, (nint)(delegate* unmanaged<nint, int, nint, int>)&Attributes);
    }

    /// <summary>
    /// The game's import slots that hold <paramref name="dll"/>!<paramref name="name"/>, each with what it holds now;
    /// a slot that another module has taken over (a hook of someone else's) is refused.
    /// </summary>
    internal static List<(nint Slot, nint Held)> Imports(string dll, string name)
    {
        var slots = new List<(nint Slot, nint Held)>();
        foreach (var slot in SaveSpool.ImportSlots(NativeLibrary.GetMainProgramHandle(), dll, name))
        {
            var held = *(nint*)slot;
            if (!SystemModule(held)) throw new InvalidOperationException($"{dll}!{name} is already taken over by another module");
            slots.Add((slot, held));
        }
        if (slots.Count == 0) throw new InvalidOperationException($"the game does not import {dll}!{name}");
        return slots;
    }

    /// <summary>Points an import slot at <paramref name="function"/>; what it held must still be there.</summary>
    internal static void Point(nint slot, nint function)
    {
        var raw = stackalloc byte[16];
        *(nint*)raw = *(nint*)slot;
        *(nint*)(raw + 8) = function;
        Patches.Bytes(slot, Convert.ToHexString(new ReadOnlySpan<byte>(raw, 8)), Convert.ToHexString(new ReadOnlySpan<byte>(raw + 8, 8)));
    }

    /// <summary>Whether Windows' own code lives at <paramref name="address"/>: a system module's, not a hook that somebody else placed.</summary>
    internal static bool SystemModule(nint address)
    {
        if (address == 0) return false;
        foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
            if (address >= module.BaseAddress && address < module.BaseAddress + module.ModuleMemorySize)
            {
                var name = module.ModuleName;
                return name.Equals("kernel32.dll", StringComparison.OrdinalIgnoreCase) || name.Equals("kernelbase.dll", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase) || name.StartsWith("api-ms-win-", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("ext-ms-win-", StringComparison.OrdinalIgnoreCase);
            }
        return false;
    }

    /// <summary>GetFileAttributesExW: while loading, a file the table knows is answered from it.</summary>
    [UnmanagedCallersOnly]
    private static int Attributes(nint name, int level, nint information)
    {
        // Loading over, or no table: straight on.
        if (Volatile.Read(ref _attributesDone) != 0 || _cache == null) return _attributes != null ? _attributes(name, level, information) : 0;
        var cache = _cache;
        if (!cache.Done)
        {
            if (_installed != 0 && Kernel.GetTickCount64() - _installed >= ReclaimAfterMs || MentionsSaves((ushort*)name)) cache.Reclaim();
            else if (name != 0 && information != 0 && level == 0)
            {
                Span<byte> ascii = stackalloc byte[MostPath];
                if (Ascii((ushort*)name, ascii, out var length) && length > 0 && cache.TryAttributes(ascii[..length], (byte*)information, out var error))
                {
                    if (error != 0)
                    {
                        Fail(error);
                        return 0;
                    }
                    return 1;
                }
            }
        }
        else Volatile.Write(ref _attributesDone, 1);
        return _attributes != null ? _attributes(name, level, information) : 0;
    }
}
