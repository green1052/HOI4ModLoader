using System.Runtime.InteropServices;
using System.Text;

namespace HOI4ModLoader.Bootstrap;

/// <summary>
/// Start-up prefetch, since a cold start mostly waits on the disk. Each start records the files the game reads in its first
/// two minutes (into HOI4ModLoader\cache\prefetch.txt). The next start reads them into the file cache on four threads
/// threads before the game asks. HOI4ModLoader\no-prefetch turns it off.
/// </summary>
internal static unsafe class Prefetch
{
    private const int RecordMs = 120000, PrefetchMs = 90000, Readers = 4;
    private static string[] _files = [];
    private static int _next = -1;
    private static long _deadline;

    /// <summary>Called first thing at the exe's entry point, before the game reads anything.</summary>
    public static void Start(string mods)
    {
        if (File.Exists(Path.Combine(mods, "no-prefetch"))) return;
        var list = Path.Combine(Directory.CreateDirectory(Path.Combine(mods, "cache")).FullName, "prefetch.txt");
        // Music is opened at start but streamed a track at a time; read whole it was over half the list's bytes.
        try { _files = File.ReadAllLines(list).Where(line => line.Length > 0 && !line.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) && !line.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)).ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // first start: no list yet
        _deadline = Environment.TickCount64 + PrefetchMs;
        for (var i = 0; i < Readers && _files.Length > 0; i++) new Thread(Read) { IsBackground = true, Name = "HOI4ModLoader prefetch" }.Start();
        if (Record() != 0) new Thread(() => Save(list)) { IsBackground = true, Name = "HOI4ModLoader prefetch list" }.Start();
    }

    private static void Read()
    {
        var buffer = new byte[1 << 20];
        for (int i; (i = Interlocked.Increment(ref _next)) < _files.Length && Environment.TickCount64 < _deadline;)
        {
            try
            {
                using var file = File.OpenHandle(_files[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
                for (long at = 0, got; (got = RandomAccess.Read(file, buffer, at)) > 0; at += got) { }
            }
            catch (Exception) { } // an exception here would end the game
        }
    }

    private static void Save(string list)
    {
        Thread.Sleep(RecordMs);
        var recorded = Stop(out var length);
        try
        {
            if (length == 0) return;
            var seen = new HashSet<string>();
            var text = new StringBuilder();
            foreach (var path in new string(recorded, 0, (int)length).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                if (seen.Add(path)) text.Append(path).Append('\n'); // first-open order
            File.WriteAllText(list + ".tmp", text.ToString());
            File.Move(list + ".tmp", list, true);
        }
        catch (Exception) { } // keep the old list; an exception here would end the game
        finally { HeapFree(_heap, 0, recorded); }
    }

    // ---- the recorder: hoi4.exe's import of CreateFileW, pointed at RecordingCreateFileW while the list is made ----

    private const nuint RecordCap = 64u << 20; // bytes; past it nothing more is recorded
    private static readonly object Gate = new();
    private static volatile int _recording;
    private static nint _heap, _createFile; // the process heap (the list's), and what the import slot held: kernel32's CreateFileW
    private static char* _list; // "path\n" per open, in order, repeats included; on the process heap
    private static nuint _length, _capacity; // in chars

    /// <summary>Points hoi4.exe's import of kernel32's CreateFileW at <see cref="RecordingCreateFileW"/>; 0 if it has none.</summary>
    private static int Record()
    {
        byte* exe = (byte*)GetModuleHandleW(null);
        _heap = GetProcessHeap();
        nint real = GetProcAddress(GetModuleHandleW("kernel32.dll"), "CreateFileW");
        byte* nt = exe + *(int*)(exe + 0x3C); // IMAGE_NT_HEADERS64
        for (uint* dll = (uint*)(exe + *(uint*)(nt + 0x18 + 0x70 + 8)); dll[3] != 0; dll += 5) // OptionalHeader.DataDirectory[1] (the imports): a descriptor is 5 uints, its Name at +12 and FirstThunk at +16
            for (nint* slot = (nint*)(exe + dll[4]); *slot != 0; slot++)
                if (*slot == real)
                {
                    VirtualProtect(slot, (nuint)sizeof(nint), 0x04 /* PAGE_READWRITE */, out var old);
                    _createFile = real;
                    _recording = 1;
                    *slot = (nint)(delegate* unmanaged<char*, uint, uint, nint, uint, uint, nint, nint>)&RecordingCreateFileW;
                    VirtualProtect(slot, (nuint)sizeof(nint), old, out _);
                    return 1;
                }
        return 0;
    }

    /// <summary>In place of hoi4.exe's CreateFileW: the real one, then the path is listed (existing files opened for reading).</summary>
    [UnmanagedCallersOnly]
    private static nint RecordingCreateFileW(char* name, uint access, uint share, nint security, uint disposition, uint flags, nint templateFile)
    {
        nint file = ((delegate* unmanaged<char*, uint, uint, nint, uint, uint, nint, nint>)_createFile)(name, access, share, security, disposition, flags, templateFile);
        uint error = GetLastError(); // the caller's: put back on return, as the way out of managed code may change it
        if (file != -1 && name != null && _recording != 0 && (access & 0x80000000 /* GENERIC_READ */) != 0 && disposition == 3 /* OPEN_EXISTING */
            && (flags & 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */) == 0)
        {
            nuint n = 1; // the path and its '\n'
            for (char* c = name; *c != 0; c++) n++;
            lock (Gate)
            {
                if (_recording != 0 && _length + n > _capacity && (_capacity + n) * 2 * sizeof(char) <= RecordCap)
                {
                    var capacity = (_capacity + n) * 2;
                    var grown = (char*)(_list != null ? HeapReAlloc(_heap, 0, _list, capacity * sizeof(char)) : HeapAlloc(_heap, 0, capacity * sizeof(char))); // null when out of memory: the list stays as it is
                    if (grown != null) { _list = grown; _capacity = capacity; }
                }
                if (_recording != 0 && _length + n <= _capacity)
                {
                    NativeMemory.Copy(name, _list + _length, (n - 1) * sizeof(char));
                    _list[_length + n - 1] = '\n';
                    _length += n;
                }
            }
        }
        SetLastError(error);
        return file;
    }

    /// <summary>Stops recording and returns the list (free it with <see cref="HeapFree"/>). The hook stays, passing calls through.</summary>
    private static char* Stop(out nuint length)
    {
        lock (Gate)
        {
            _recording = 0;
            var list = _list;
            length = _length;
            _list = null;
            _length = _capacity = 0;
            return list;
        }
    }

    [DllImport("kernel32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? module);

    [DllImport("kernel32", ExactSpelling = true, CharSet = CharSet.Ansi)]
    private static extern nint GetProcAddress(nint module, string name);

    [DllImport("kernel32", ExactSpelling = true)]
    private static extern int VirtualProtect(void* at, nuint size, uint protect, out uint old);

    [DllImport("kernel32", ExactSpelling = true)]
    private static extern nint GetProcessHeap();

    [DllImport("kernel32", ExactSpelling = true)]
    private static extern void* HeapAlloc(nint heap, uint flags, nuint bytes);

    [DllImport("kernel32", ExactSpelling = true)]
    private static extern void* HeapReAlloc(nint heap, uint flags, void* block, nuint bytes);

    [DllImport("kernel32", ExactSpelling = true)]
    private static extern int HeapFree(nint heap, uint flags, void* block);

    [DllImport("kernel32", ExactSpelling = true), SuppressGCTransition]
    private static extern uint GetLastError();

    [DllImport("kernel32", ExactSpelling = true), SuppressGCTransition]
    private static extern void SetLastError(uint error);
}
