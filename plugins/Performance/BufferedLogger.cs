using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The game's log file is written through PhysFS without a buffer, and flushed on every line. The first time the
/// logger flushes a file it has open for writing, that file gets a 64 KB buffer; from then on a flush within 300
/// milliseconds of the last one is skipped. A save held in memory for the background is never touched.
/// </summary>
internal static unsafe class BufferedLogger
{
    [Function(CallingConventions.Microsoft)] private delegate void FlushFn(nint logger);

    private const int SlotCount = 32;
    private const ulong BufferBytes = 65536;

    /// <summary>One logger's file and when it was last flushed.</summary>
    internal struct Slot
    {
        internal nint Logger, File;
        internal long LastFlush;
    }

    private static readonly Lock Gate = new();
    private static readonly Slot[] Slots = new Slot[SlotCount];
    private static IHook<FlushFn>? _flush;
    private static delegate* unmanaged<nint> _getMutex;
    private static delegate* unmanaged<nint, void> _lockMutex, _unlockMutex;
    private static nint _physfsVtable;
    private static delegate* unmanaged<nint, ulong, int> _setBuffer;
    private static long _interval;

    /// <summary>Installs the buffer on the logger's flush; what fails is logged and off. The buffer is asked through PHYSFS_setBuffer's own address.</summary>
    internal static void Install(Logger log) => Part.Try(log, "the file logger's buffer", () =>
    {
        var flush = Sig.Find(Signatures.FileLoggerFlush);
        if (!MutexHelpers(Image.Game, (byte*)flush, out var get, out var take, out var release)) throw new InvalidOperationException("the file logger's flush does not show its mutex");
        _getMutex = (delegate* unmanaged<nint>)get;
        _lockMutex = (delegate* unmanaged<nint, void>)take;
        _unlockMutex = (delegate* unmanaged<nint, void>)release;
        _physfsVtable = VtableHolding(NativeLibrary.GetMainProgramHandle(), Sig.Find(Signatures.PhysfsVirtualFileFlush), 3);
        if (_physfsVtable == 0) throw new InvalidOperationException("the PhysFS virtual file's vtable was not found");
        _setBuffer = (delegate* unmanaged<nint, ulong, int>)Sig.Find(Signatures.PhysfsSetBuffer);
        if (Kernel.QueryPerformanceFrequency(out var frequency) && frequency > 0) _interval = frequency * 300 / 1000;
        _flush = Patches.Hook<FlushFn>(flush, Flush);
        log.Info("file logger: a 64 KB buffer, flushed at most every 300 ms");
    });

    /// <summary>
    /// The mutex the flush at <paramref name="code"/> takes, read from its code: the test of the logger's byte at +0x50
    /// and the jump that end it early; after them the first two calls are the mutex's getter and its lock, and the
    /// last call before the function's end its unlock. False when the code is not shaped like that.
    /// </summary>
    internal static bool MutexHelpers(Image image, byte* code, out nint get, out nint take, out nint release)
    {
        get = take = release = 0;
        ReadOnlySpan<byte> flagTest = [0xF6, 0x41, 0x50, 0x01];
        var tested = new ReadOnlySpan<byte>(code, 0x40 - 10).IndexOf(flagTest);
        if (tested < 0) return false;
        var jump = tested + 4;
        int epilogue;
        if (code[jump] == 0x0F && code[jump + 1] == 0x85)
        {
            epilogue = jump + 6 + MemoryMarshal.Read<int>(new ReadOnlySpan<byte>(code + jump + 2, 4));
            if (epilogue <= jump + 0x26 || epilogue >= 0x180) return false;
            jump += 6;
        }
        else if (code[jump] == 0x75)
        {
            epilogue = jump + 2 + *(sbyte*)(code + jump + 1);
            if (epilogue <= jump + 0x22 || epilogue >= 0x180) return false;
            jump += 2;
        }
        else return false;

        var at = (nint)code;
        var lastCall = 0;
        for (var offset = jump; offset + 5 <= epilogue; offset++)
        {
            if (code[offset] != 0xE8) continue;
            var target = at + offset + 5 + MemoryMarshal.Read<int>(new ReadOnlySpan<byte>(code + offset + 1, 4));
            if (!image.InCode(target, 1)) continue;
            if (get == 0 && offset < jump + 0x20) get = target;
            else if (get != 0 && take == 0 && offset < jump + 0x30) take = target;
            release = target;
            lastCall = offset;
        }
        if (get == 0 || take == 0 || release == 0 || get == take || take == release || lastCall + 0x10 < epilogue) return false;
        var getter = (byte*)get;
        return getter[0] == 0x48 && getter[1] == 0x8D && getter[2] == 0x05 && getter[7] == 0xC3; // mov rax,[mutex]; ret
    }

    /// <summary>
    /// The vtable in <paramref name="module"/>'s data that holds <paramref name="function"/> (as the module's pointers store it)
    /// in its slot <paramref name="slot"/> (counted from 0): the data pointers equal to it are looked for. 0 when there is none.
    /// </summary>
    internal static nint VtableHolding(nint module, nint function, int slot)
    {
        var exe = module;
        var nt = exe + *(int*)(exe + 0x3C);
        var optionalSize = *(ushort*)(nt + 20);
        var needle = BitConverter.GetBytes(function);
        for (var i = 0; i < *(ushort*)(nt + 6); i++)
        {
            var section = nt + 24 + optionalSize + 40 * i;
            if ((*(uint*)(section + 36) & 0x20000000) != 0) continue; // executable: code, not data
            var at = exe + *(int*)(section + 12);
            var data = new ReadOnlySpan<byte>((void*)at, (int)Math.Min(*(uint*)(section + 8), *(uint*)(section + 16)));
            var hit = data.IndexOf(needle);
            if (hit >= 0) return at + hit - slot * 8;
        }
        return 0;
    }

    /// <summary>
    /// What the logger's flush decides for a file first seen or seen again: a new logger or file gets the buffer and is
    /// flushed now; a flush within the interval of the last is skipped; otherwise it is flushed and the time noted.
    /// </summary>
    internal static (bool Buffer, bool Skip) Decide(Span<Slot> slots, nint logger, nint file, long now, long interval)
    {
        var found = SlotCount;
        var empty = SlotCount;
        var oldest = 0;
        for (var i = 0; i < SlotCount; i++)
        {
            if (slots[i].Logger == logger) { found = i; break; }
            if (empty == SlotCount && slots[i].Logger == 0) empty = i;
            if (slots[i].LastFlush < slots[oldest].LastFlush) oldest = i;
        }
        var index = found < SlotCount ? found : empty < SlotCount ? empty : oldest;
        ref var slot = ref slots[index];
        if (slot.Logger != logger || slot.File != file)
        {
            slot = new Slot { Logger = logger, File = file, LastFlush = now };
            return (true, false);
        }
        if (interval > 0 && now >= slot.LastFlush && now - slot.LastFlush < interval) return (false, true);
        slot.LastFlush = now;
        return (false, false);
    }

    /// <summary>
    /// The PhysFS file the logger writes through, when its archive is a PhysFS one that is open for writing and not a
    /// save held in memory; 0 otherwise.
    /// </summary>
    private static nint LogFile(nint logger)
    {
        var archive = *(nint*)(logger + 0x48);
        if (archive == 0 || _physfsVtable == 0) return 0;
        var file = *(nint*)(archive + 0x08);
        if (file == 0 || *(nint*)file != _physfsVtable) return 0;
        var physfs = *(nint*)(file + 0x10);
        return physfs != 0 && !SaveSpool.IsSpool(physfs) && *(byte*)(physfs + 8) == 0 ? physfs : 0; // for writing
    }

    /// <summary>CFileLogger::Flush.</summary>
    private static void Flush(nint logger)
    {
        if (logger == 0 || _getMutex == null)
        {
            _flush!.OriginalFunction(logger);
            return;
        }
        if ((*(byte*)(logger + 0x50) & 1) != 0) return;
        var mutex = _getMutex();
        if (mutex != 0) _lockMutex(mutex);
        var buffer = false;
        var skip = false;
        try
        {
            var file = LogFile(logger);
            if (file != 0)
            {
                Kernel.QueryPerformanceCounter(out var now);
                lock (Gate) (buffer, skip) = Decide(Slots, logger, file, now, _interval);
                if (buffer) _setBuffer(file, BufferBytes);
            }
        }
        finally
        {
            if (mutex != 0) _unlockMutex(mutex);
        }
        if (!skip) _flush!.OriginalFunction(logger);
    }
}
