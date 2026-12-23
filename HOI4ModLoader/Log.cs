using System.Runtime.InteropServices;

namespace HOI4ModLoader;

/// <summary>
/// Writes to HOI4ModLoader\LogOutput.log, cleared every launch. Past MaxBytes it rolls over to LogOutput.old.log.
/// </summary>
public sealed class Logger(string source)
{
    private static readonly string Path = System.IO.Path.Combine(Loader.ModsDir, "LogOutput.log");
    private static readonly string OldPath = System.IO.Path.Combine(Loader.ModsDir, "LogOutput.old.log");
    private const long MaxBytes = 20L << 20;

    /// <summary>[Debug] VerboseLog: <see cref="Debug"/> lines are written too.</summary>
    public static bool Verbose { get; internal set; }
    private static readonly Lock Gate = new();
    private static StreamWriter? _writer; // kept open: AI plugins log many lines

    /// <summary>Writes an INFO line: what a plugin did.</summary>
    public void Info(string message) => Write(source, "INFO ", message);

    /// <summary>
    /// Writes a DEBUG line, only with [Debug] VerboseLog on: frequent detail (each division moved, each front's numbers)
    /// for tracing decisions.
    /// </summary>
    public void Debug(string message)
    {
        if (Verbose) Write(source, "DEBUG", message);
    }

    /// <summary>Writes an ERROR line: something failed or is missing (a signature, a file, a setting).</summary>
    public void Error(string message) => Write(source, "ERROR", message);

    /// <summary>
    /// Runs <paramref name="action"/>, logging its first exception per <paramref name="what"/> (then, once a minute, how
    /// often it repeated) instead of throwing. For code after a hook's original (the hook guard would run the original
    /// again), timers and UI callbacks.
    /// </summary>
    public void Guard(string what, Action action)
    {
        try { action(); }
        catch (Exception e) { Failed(what, e); }
    }

    /// <summary>
    /// <see cref="Guard(string, Action)"/> without a closure to allocate: for hooks that run every frame or for every item.
    /// Pass what the action needs as <paramref name="state"/> (a value tuple) and make the lambda static.
    /// </summary>
    public void Guard<T>(string what, T state, Action<T> action)
    {
        try { action(state); }
        catch (Exception e) { Failed(what, e); }
    }

    /// <summary>
    /// Logs <paramref name="e"/> under <paramref name="what"/> the way <see cref="Guard"/> would: in full the first time,
    /// then (once a minute) how often it repeated. For code no <see cref="Guard"/> wraps and that must not throw, such as
    /// a detour the game calls as a raw function pointer.
    /// </summary>
    public void Once(string what, Exception e) => Failed(what, e);

    // Guard failures per source and what, counted since each was last logged. Static: AI threads guard too.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Source, string What), int> Failures = new();

    private void Failed(string what, Exception e)
    {
        if (Failures.AddOrUpdate((source, what), 1, (_, count) => count + 1) == 1) Error($"{what}: {e}");
    }

    /// <summary>
    /// Logs how often each guarded action failed again since it was last logged, so a repeat is not silent. Once a minute,
    /// on the main thread.
    /// </summary>
    internal static void ReportRepeats()
    {
        foreach (var ((source, what), count) in Failures)
            if (count > 1 && Failures.TryUpdate((source, what), 1, count)) Write(source, "ERROR", $"{what}: failed {count - 1} more times since it was last logged");
    }

    private static void Write(string source, string level, string message)
    {
        try
        {
            lock (Gate)
            {
                if (_writer != null && _writer.BaseStream.Position > MaxBytes)
                {
                    _writer.Dispose();
                    _writer = null;
                    File.Move(Path, OldPath, true); // if locked, the next line tries again
                }
                _writer ??= new StreamWriter(new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
                _writer.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {level} [{source}] {message}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a locked log must not crash the game
    }

    internal static void Reset()
    {
        try
        {
            lock (Gate)
            {
                _writer?.Dispose();
                _writer = null;
                File.WriteAllText(Path, "");
                File.Delete(OldPath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Which loader or plugin code the current thread is in, kept in version.dll so its crash handler can name the hook or
/// timer in HOI4ModLoader\crash.log. <see cref="Patches.Hook"/> and <see cref="MainThread.Every"/> set it; wrap other code
/// a game thread enters (e.g. a thunk called from a <see cref="Patches.Asm"/> hook) in <see cref="Enter"/> / <see cref="Leave"/>.
/// </summary>
public static unsafe class Breadcrumb
{
    private static readonly delegate* unmanaged[SuppressGCTransition]<nint, nint> EnterFn = (delegate* unmanaged[SuppressGCTransition]<nint, nint>)Export("hm_enter");
    private static readonly delegate* unmanaged[SuppressGCTransition]<nint, void> LeaveFn = (delegate* unmanaged[SuppressGCTransition]<nint, void>)Export("hm_leave");
    private static readonly nint Exe = NativeLibrary.GetMainProgramHandle();
    private static readonly int ExeSize = *(int*)(Exe + *(int*)(Exe + 0x3C) + 0x50); // IMAGE_NT_HEADERS64.OptionalHeader.SizeOfImage
    // One copy per text: every reload labels the same hooks and timers again.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, nint> Labels = new();

    /// <summary>A label for <see cref="Enter"/>: a native copy, never freed (the crash handler reads it on any thread).</summary>
    public static nint Label(string text) => Labels.GetOrAdd(text, static t => Marshal.StringToHGlobalAnsi(t));

    /// <summary>"hoi4.exe+0x1A2B3C" for an address in the exe, else the absolute address.</summary>
    public static string Where(nint at) => at >= Exe && at - Exe < ExeSize ? $"hoi4.exe+0x{at - Exe:X}" : $"0x{at:X}";

    /// <summary>Marks this thread as in <paramref name="label"/>; returns what to pass to <see cref="Leave"/> (in a finally).</summary>
    public static nint Enter(nint label) => EnterFn == null ? 0 : EnterFn(label);

    /// <summary>Restores the mark <see cref="Enter"/> returned.</summary>
    public static void Leave(nint previous)
    {
        if (LeaveFn != null) LeaveFn(previous);
    }

    private static nint Export(string name) =>
        NativeLibrary.TryLoad(Path.Combine(Loader.GameDir, "version.dll"), out var version)
        && NativeLibrary.TryGetExport(version, name, out var function) ? function : 0; // older version.dll: no breadcrumbs
}
