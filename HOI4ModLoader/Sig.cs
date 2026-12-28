using System.Runtime.InteropServices;
using System.Text;

namespace HOI4ModLoader;

/// <summary>
/// Marks a `const string` IDA-style pattern, so the signature tests check it against the installed hoi4.exe.
/// Arguments mirror <see cref="Image.FindAll"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class SignatureAttribute(int count = 1) : Attribute
{
    /// <summary>How many matches the pattern must have.</summary>
    public int Count { get; } = count;

    /// <summary>A string the matching function must reference (see <see cref="Image.FindAll"/>), for patterns not unique alone.</summary>
    public string? Anchor { get; init; }
}

/// <summary>Marks a `const string` C++ class name for <see cref="Sig.VTable"/>, so the tests check it too.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class VTableAttribute : Attribute;

/// <summary>Finds code in hoi4.exe by IDA-style byte patterns ("48 8B ?? 05"), since the game ships no symbols.</summary>
public static class Sig
{
    /// <summary>The unique match in the running game; throws on 0 or 2+ matches.</summary>
    public static nint Find(string pattern, string? anchor = null) => Image.Game.FindAll(pattern, 1, anchor)[0];

    /// <summary>All matches; throws unless there are exactly <paramref name="count"/>.</summary>
    public static nint[] FindAll(string pattern, int count, string? anchor = null) => Image.Game.FindAll(pattern, count, anchor);

    /// <summary>vtable of the C++ class <paramref name="className"/> (e.g. "CSetResearchCommand"), found through its RTTI.</summary>
    public static nint VTable(string className) => Image.Game.VTable(className);

    /// <summary>
    /// The function containing <paramref name="at"/>: where it begins and where it ends. (0, 0) outside every function.
    /// A function whose unwind info is split in chained parts counts as one.
    /// </summary>
    public static (nint Begin, nint End) Function(nint at) => Image.Game.Function(at);

    /// <summary>Every direct call (<c>E8 rel32</c>) in the game's code to <paramref name="target"/>, by call site, in address order.</summary>
    public static nint[] Callers(nint target) => Image.Game.Callers(target);

    /// <summary>
    /// Every <c>lea/mov reg,[rip+disp32]</c> that takes the address of the exact null-terminated ASCII string
    /// <paramref name="text"/>, in address order.
    /// </summary>
    public static nint[] References(string text) => Image.Game.References(text);

    /// <summary>The pointer stored at <paramref name="at"/> in the game's data, as an address of the running game.</summary>
    public static nint Pointer(nint at) => Image.Game.Pointer(at);

    /// <summary>
    /// A plugin's check of the function each hit of a pattern lies in (the pattern, the hit), set before the plugin's
    /// first lookup. A hit it refuses makes the lookup throw, so a hook that depends on the function's code stays off
    /// when the code is not as the plugin knows it.
    /// </summary>
    public static Func<string, nint, bool>? BodyContract;

    /// <summary>The code the game shipped in [<paramref name="begin"/>, <paramref name="end"/>) of a code section, with patched bytes restored.</summary>
    public static ReadOnlySpan<byte> Code(nint begin, nint end) => Image.Game.Code(begin, end);
}

/// <summary>A PE image mapped in memory: the running game, or hoi4.exe mapped as data (tests).</summary>
public sealed unsafe partial class Image
{
    /// <summary>The running hoi4.exe.</summary>
    public static readonly Image Game = new(NativeLibrary.GetMainProgramHandle());

    /// <summary>Where the image is mapped: an address is <see cref="Base"/> plus its RVA.</summary>
    internal nint Base => _base;

    /// <summary>
    /// Guards the lookup caches and <see cref="Patches.Originals"/>: game threads look up lazily while a reload adds to them.
    /// </summary>
    internal static readonly Lock Gate = new();

    private readonly nint _base;
    private readonly long _pointerBase; // base for absolute pointers: actual when loaded, preferred when mapped as data
    private readonly List<(nint Start, int Size, bool Code)> _sections = [];
    private readonly (int Begin, int End, int Unwind)[] _functions;
    private readonly Dictionary<nint, (int Version, byte[] Bytes)> _pristine = []; // code sections with original bytes restored
    private readonly Dictionary<object, object> _lookups = [];                        // FindAll and VTable results or exceptions
    private readonly string _version;                                                  // the exe's link time and size
    private Dictionary<string, string>? _stored;                                       // results from earlier starts

    private Image(nint b, bool relocated = true)
    {
        _base = b;
        var nt = b + *(int*)(b + 0x3C);
        int count = *(ushort*)(nt + 6);
        var opt = nt + 24;
        _pointerBase = relocated ? b : *(long*)(opt + 24);
        _version = $"{*(uint*)(nt + 8):x8}-{*(int*)(opt + 56):x8}"; // IMAGE_FILE_HEADER.TimeDateStamp, IMAGE_OPTIONAL_HEADER64.SizeOfImage
        var sec = opt + *(ushort*)(nt + 20);
        for (var i = 0; i < count; i++, sec += 40)
            _sections.Add((b + *(int*)(sec + 12), *(int*)(sec + 8), (*(uint*)(sec + 36) & 0x20000000) != 0)); // IMAGE_SCN_MEM_EXECUTE

        // .pdata (exception directory, data directory #3): RUNTIME_FUNCTION { Begin, End, UnwindInfo } RVAs, sorted by Begin.
        var dir = opt + 112 + 3 * 8;
        var pdata = new ReadOnlySpan<int>((void*)(b + *(int*)dir), *(int*)(dir + 4) / 4);
        _functions = new (int Begin, int End, int Unwind)[pdata.Length / 3];
        for (var i = 0; i < _functions.Length; i++) _functions[i] = (pdata[i * 3], pdata[i * 3 + 1], pdata[i * 3 + 2]);
    }

    /// <summary>
    /// The function containing <paramref name="address"/>: where it begins and where it ends. (0, 0) outside every
    /// function. A function whose unwind info is split in chained parts (a second .pdata entry whose UNWIND_INFO
    /// chains to the first) counts as one, from the first part's begin to the last part's end.
    /// </summary>
    public (nint Begin, nint End) Function(nint address)
    {
        var rva = (int)(address - _base);
        var i = IndexOfFunction(rva);
        if (i < 0) return (0, 0);
        var unwind = _functions[i].Unwind;
        for (var depth = 0; depth < 16 && unwind != 0; depth++)
        {
            const byte chained = 4, handler = 3; // UNW_FLAG_CHAININFO, UNW_FLAG_EHANDLER | UNW_FLAG_UHANDLER
            var info = _base + unwind;
            var flags = *(byte*)info >> 3;
            if ((flags & chained) == 0 || (flags & handler) != 0) break; // a chained part with a handler: its data has no known size
            var parent = _base + unwind + 4 + (*(byte*)(info + 2) + 1 & ~1) * 2; // the header, then the unwind codes, each 2 bytes, an even count
            var begin = *(int*)parent;
            if (begin <= 0 || begin >= _functions[i].Begin) break; // no progress
            var j = IndexOfFunction(begin);
            if (j < 0) break;
            (i, unwind) = (j, _functions[j].Unwind);
        }
        return (_base + _functions[i].Begin, _base + _functions[i].End);
    }

    /// <summary>The index of the .pdata entry containing the RVA, -1 when there is none.</summary>
    private int IndexOfFunction(int rva)
    {
        int lo = 0, hi = _functions.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (rva < _functions[mid].Begin) hi = mid - 1;
            else if (rva >= _functions[mid].End) lo = mid + 1;
            else return mid;
        }
        return -1;
    }

    /// <summary>
    /// The pointer stored at <paramref name="at"/>: an absolute address as the exe was linked, turned into one of the
    /// image as it is mapped (the tests map the exe as data, somewhere else than it prefers).
    /// </summary>
    public nint Pointer(nint at) => (nint)(*(long*)at - _pointerBase) + _base;

    /// <summary>Every direct call (<c>E8 rel32</c>) in code to <paramref name="target"/>: its address, in address order.</summary>
    public nint[] Callers(nint target)
    {
        var sites = new List<nint>();
        foreach (var (start, size, code) in _sections)
        {
            if (!code) continue;
            var span = Unpatched(start, size);
            for (int i = 0, next; i + 5 <= size; i++)
            {
                if ((next = span[i..].IndexOf((byte)0xE8)) < 0) break;
                if ((i += next) + 5 > size) break;
                if (start + i + 5 + MemoryMarshal.Read<int>(span[(i + 1)..]) == target) sites.Add(start + i);
            }
        }
        return [.. sites];
    }

    /// <summary>Maps an exe/dll read-only with sections at their RVAs, without running it.</summary>
    public static Image Load(string path)
    {
        const uint asDataFile = 0x2, asImageResource = 0x20; // LOAD_LIBRARY_AS_DATAFILE, LOAD_LIBRARY_AS_IMAGE_RESOURCE
        var h = LoadLibraryExW(path, 0, asDataFile | asImageResource);
        if (h == 0) throw new FileNotFoundException($"cannot map {path} (error {Marshal.GetLastPInvokeError()})");
        return new Image(h & ~3, relocated: false); // low bits tag data-file handles
    }

    /// <summary>
    /// Every match of <paramref name="pattern"/> in code. With <paramref name="anchor"/>, only matches in functions that
    /// reference that exact string. Throws unless exactly <paramref name="count"/> match.
    /// </summary>
    public nint[] FindAll(string pattern, int count = 1, string? anchor = null) =>
        [.. Cached((pattern, count, anchor), () => Search(pattern, count, anchor),
            hits => hits.Length == count && hits.All(h => Matches(Bytes(pattern), h)) && Lets(pattern, hits))];

    /// <summary>Whether the plugin's body contract lets each hit's function stand (always, when none is set).</summary>
    private static bool Lets(string pattern, nint[] hits) => Sig.BodyContract == null || hits.All(h => Sig.BodyContract(pattern, h));

    /// <summary>The code the game shipped in [begin, end) of a code section, with patched bytes restored; empty outside one.</summary>
    public ReadOnlySpan<byte> Code(nint begin, nint end)
    {
        foreach (var (start, size, code) in _sections)
            if (code && begin >= start && end <= start + size) return Unpatched(start, size)[(int)(begin - start)..(int)(end - start)];
        return [];
    }

    /// <summary>
    /// Caches a lookup for the whole run, failures too, so a broken signature resolved every frame doesn't rescan the exe.
    /// A stored hit is used only if <paramref name="valid"/> accepts it, so a damaged cache line is scanned again.
    /// </summary>
    private T Cached<T>(object key, Func<T> find, Func<T, bool> valid) where T : notnull
    {
        lock (Gate)
        {
            if (!_lookups.TryGetValue(key, out var result))
            {
                var name = key.ToString()!; // (pattern, count, anchor) or a class name
                if (Stored()?.TryGetValue(name, out var line) == true && Parse<T>(line) is { } stored && valid((T)stored)) result = stored;
                else
                {
                    try
                    {
                        result = find();
                        Store(name, result); // only hits: failures are retried next start
                    }
                    catch (InvalidOperationException e) { result = e; }
                }
                _lookups[key] = result;
            }
            return result is Exception error ? throw new InvalidOperationException(error.Message) : (T)result;
        }
    }

    // ---- Lookups saved per exe version, saving about 3 s a start ----

    private string StoreFile => Path.Combine(Loader.ModsDir, "cache", $"signatures-{_version}.txt");

    /// <summary>Earlier starts' results for this exe ("key\tresult" lines), or null for an image mapped as data.</summary>
    private Dictionary<string, string>? Stored()
    {
        if (this != Game) return null;
        if (_stored != null) return _stored;
        _stored = [];
        try
        {
            foreach (var line in File.Exists(StoreFile) ? File.ReadAllLines(StoreFile) : [])
                if (line.IndexOf('\t') is var tab and > 0 && !line.AsSpan(tab + 1).StartsWith('!')) // "!": an old stored failure, retried
                    _stored[line[..tab]] = line[(tab + 1)..];
        }
        catch (IOException) { _stored.Clear(); } // unreadable: scan
        return _stored;
    }

    /// <summary>Appends a hit: RVAs in hex (space-separated for FindAll).</summary>
    private void Store(string name, object result)
    {
        if (Stored() is not { } stored || name.Contains('\t') || name.Contains('\n')) return;
        var value = result is nint[] hits ? string.Join(' ', hits.Select(h => (h - _base).ToString("x"))) : ((nint)result - _base).ToString("x");
        stored[name] = value;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
            File.AppendAllText(StoreFile, $"{name}\t{value}\n");
        }
        catch (IOException) { } // read-only folder: scan next start
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>A value <see cref="Store"/> wrote, or null if the line is damaged.</summary>
    private object? Parse<T>(string value)
    {
        nint[] hits;
        try { hits = value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => _base + (nint)Convert.ToInt64(h, 16)).ToArray(); }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) { return null; }
        if (hits.Length == 0) return null;
        return typeof(T) == typeof(nint[]) ? hits : hits[0];
    }

    /// <summary>Whether <paramref name="pattern"/> matches the shipped code at <paramref name="at"/>.</summary>
    private bool Matches(int[] pattern, nint at)
    {
        foreach (var (start, size, code) in _sections)
            if (code && at >= start && at + pattern.Length <= start + size)
            {
                for (var k = 0; k < pattern.Length; k++)
                    if (pattern[k] >= 0 && Shipped(at + k) != pattern[k]) return false;
                return true;
            }
        return false;
    }

    /// <summary>
    /// The byte the game shipped at <paramref name="at"/>, without copying the section like <see cref="Unpatched"/>:
    /// a stored hit is checked on every start, and a warm start must not copy 40 MB of .text.
    /// </summary>
    private byte Shipped(nint at)
    {
        if (this == Game)
            foreach (var (patched, original) in Patches.Originals) // in recording order: the earliest has the game's bytes
                if (at >= patched && at < patched + original.Length) return original[(int)(at - patched)];
        return *(byte*)at;
    }

    /// <summary>An IDA-style pattern as bytes, -1 for "??".</summary>
    private static int[] Bytes(string pattern) =>
        [.. pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => t.StartsWith('?') ? -1 : Convert.ToInt32(t, 16))];

    private nint[] Search(string pattern, int count, string? anchor)
    {
        var hits = Scan(pattern);
        if (anchor != null)
        {
            var funcs = FunctionsReferencing(anchor);
            hits = [.. hits.Where(h =>
            {
                var (begin, _) = Function(h);
                return begin != 0 && funcs.Contains((int)(begin - _base));
            })];
        }
        if (hits.Count != count)
            throw new InvalidOperationException($"pattern matched {hits.Count}x (expected {count}): {pattern}{(anchor != null ? $" in functions using \"{anchor}\"" : "")}");
        nint[] found = [.. hits];
        if (!Lets(pattern, found))
            throw new InvalidOperationException($"a hit's function is not as its body contract has it: {pattern}");
        return found;
    }

    private List<nint> Scan(string pattern)
    {
        var pat = Bytes(pattern);
        // Search for the longest run of concrete bytes (vectorized IndexOf), then compare the rest.
        var (first, length) = (-1, 0);
        for (int i = 0, run = 0; i < pat.Length; i++)
        {
            run = pat[i] < 0 ? 0 : run + 1;
            if (run > length) (first, length) = (i - run + 1, run);
        }
        if (first < 0) throw new ArgumentException("pattern has no concrete byte", nameof(pattern));
        var needle = pat[first..(first + length)].Select(b => (byte)b).ToArray();
        var hits = new List<nint>();
        foreach (var (start, size, code) in _sections)
        {
            if (!code) continue;
            var span = Unpatched(start, size);
            for (int i = first, next; i < size && (next = span[i..].IndexOf(needle)) >= 0; i++)
            {
                i += next;
                var at = i - first;
                if (at + pat.Length > size) break;
                var k = 0;
                while (k < pat.Length && (pat[k] < 0 || span[at + k] == pat[k])) k++;
                if (k == pat.Length) hits.Add(start + at);
            }
        }
        return hits;
    }

    /// <summary>A code section as the game shipped it, with patched bytes restored.</summary>
    private ReadOnlySpan<byte> Unpatched(nint start, int size)
    {
        var live = new ReadOnlySpan<byte>((void*)start, size);
        if (this != Game || !Patches.Originals.Keys.Any(a => a >= start && a < start + size)) return live;
        if (_pristine.TryGetValue(start, out var copy) && copy.Version == Patches.OriginalsVersion) return copy.Bytes;
        // Code only changes through Patches, which records originals first, so the copy only needs its overlays redone.
        var bytes = copy.Bytes ?? [.. live];
        foreach (var (at, original) in Patches.Originals.Reverse()) // earliest last: it has the game's bytes
        {
            var offset = (int)(at - start);
            if (offset >= 0 && offset < size) original.AsSpan(0, Math.Min(original.Length, size - offset)).CopyTo(bytes.AsSpan(offset));
        }
        _pristine[start] = (Patches.OriginalsVersion, bytes);
        return bytes;
    }

    /// <summary>
    /// vtable of <paramref name="className"/> via MSVC RTTI: type descriptor ".?AV&lt;name&gt;@@" &lt;- complete object
    /// locator (signature 1, offset 0, by RVA) &lt;- vtable slot -1.
    /// </summary>
    public nint VTable(string className) => Cached(className, () => FindVTable(className), vt => IsVTableOf(vt, className));

    /// <summary>Whether slot -1 of <paramref name="vt"/> is a complete object locator whose type is <paramref name="className"/>.</summary>
    private bool IsVTableOf(nint vt, string className)
    {
        if (!InData(vt - 8, 8)) return false;
        var col = (nint)(*(long*)(vt - 8) - _pointerBase) + _base;
        if (!InData(col, 16) || *(int*)col != 1) return false;
        var td = _base + *(int*)(col + 12);
        var name = Encoding.ASCII.GetBytes($".?AV{className}@@\0");
        return InData(td + 16, name.Length) && new ReadOnlySpan<byte>((void*)(td + 16), name.Length).SequenceEqual(name);
    }

    /// <summary>Whether [at, at + length) lies in a code section.</summary>
    public bool InCode(nint at, int length) => _sections.Any(s => s.Code && at >= s.Start && at + length <= s.Start + s.Size);

    /// <summary>Whether [at, at + length) lies in a data section.</summary>
    public bool InData(nint at, int length) => _sections.Any(s => !s.Code && at >= s.Start && at + length <= s.Start + s.Size);

    private nint FindVTable(string className)
    {
        var name = FindData(Encoding.ASCII.GetBytes($".?AV{className}@@\0"));
        if (name.Count != 1) throw new InvalidOperationException($"RTTI for {className} found {name.Count}x");
        var td = (int)(name[0] - 16 - _base);

        var locators = FindData(BitConverter.GetBytes(td)).Where(a => *(int*)(a - 12) == 1 && *(int*)(a - 8) == 0).Select(a => a - 12).ToList();
        var vtables = locators.SelectMany(col => FindData(BitConverter.GetBytes(_pointerBase + (col - _base)))).Select(a => a + 8).ToList();
        if (vtables.Count != 1) throw new InvalidOperationException($"vtable of {className} found {vtables.Count}x");
        return vtables[0];
    }

    /// <summary>
    /// Whether the C++ object at <paramref name="obj"/> is or derives from <paramref name="className"/>, like dynamic_cast,
    /// via the RTTI class hierarchy. Builds no string: the multiplayer check polls it every 250 ms.
    /// </summary>
    public bool IsA(nint obj, string className)
    {
        var locator = (nint)(*(long*)(*(nint*)obj - 8) - _pointerBase) + _base;
        var hierarchy = _base + *(int*)(locator + 16);
        var bases = _base + *(int*)(hierarchy + 12);
        for (int i = 0, n = *(int*)(hierarchy + 8); i < n; i++)
            if (Named(_base + *(int*)(_base + *(int*)(bases + 4 * i)) + 16, className)) return true;
        return false;
    }

    /// <summary>Whether the RTTI type descriptor's name at <paramref name="at"/> is ".?AV{className}@@", read byte by byte.</summary>
    private static bool Named(nint at, string className)
    {
        if (*(uint*)at != 0x56413F2E) return false; // ".?AV"
        for (var i = 0; i < className.Length; i++)
            if (*(byte*)(at + 4 + i) != className[i]) return false;
        var end = at + 4 + className.Length;
        return *(byte*)end == '@' && *(byte*)(end + 1) == '@' && *(byte*)(end + 2) == 0;
    }

    private List<nint> FindData(byte[] needle)
    {
        var hits = new List<nint>();
        foreach (var (start, size, code) in _sections)
        {
            if (code) continue;
            var span = new ReadOnlySpan<byte>((void*)start, size);
            for (int i = 0, n; (n = span[i..].IndexOf(needle)) >= 0; i += n + 1) hits.Add(start + i + n);
        }
        return hits;
    }

    /// <summary>Functions (begin RVAs) that take the address of the null-terminated ASCII string <paramref name="text"/> (<see cref="References"/>).</summary>
    private HashSet<int> FunctionsReferencing(string text) => References(text).Select(a => (int)(Function(a).Begin - _base)).Where(f => f != 0).ToHashSet();

    /// <summary>
    /// Every <c>lea/mov reg,[rip+disp32]</c> that takes the address of the null-terminated ASCII string
    /// <paramref name="text"/> (not a longer string's tail), in address order.
    /// </summary>
    public nint[] References(string text)
    {
        var strings = FindData(Encoding.ASCII.GetBytes(text + "\0")).Where(a => *(byte*)(a - 1) == 0).ToHashSet();

        var sites = new List<nint>();
        foreach (var (start, size, code) in _sections)
        {
            if (!code) continue;
            var span = Unpatched(start, size); // a hook over the lea must not hide it
            for (var i = 0; i + 7 <= size; i++)
            {
                // REX.W (48/4C) + 8D (lea) or 8B (mov), ModRM mod=00 rm=101: [rip+disp32]
                if ((span[i] & 0xFB) != 0x48 || (span[i + 1] != 0x8D && span[i + 1] != 0x8B) || (span[i + 2] & 0xC7) != 0x05) continue;
                if (strings.Contains(start + i + 7 + MemoryMarshal.Read<int>(span[(i + 3)..]))) sites.Add(start + i);
            }
        }
        return [.. sites];
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryExW(string path, nint file, uint flags);
}
