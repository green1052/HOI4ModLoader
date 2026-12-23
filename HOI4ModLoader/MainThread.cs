using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HOI4ModLoader;

/// <summary>
/// Periodic callbacks on the game's main (UI) thread, hooked into its message pump. The UI reads game state and sends
/// commands there, so plugins can too.
/// </summary>
public static class MainThread
{
    [Function(CallingConventions.Microsoft)]
    public delegate int PeekMessageFn(nint msg, nint hwnd, uint min, uint max, uint remove);

    private static readonly int Id = Environment.CurrentManagedThreadId; // plugins load on the main thread
    private static readonly List<Timer> Timers = [];
    private static readonly List<Timer> Due = []; // Timers as they were when the pass began: a timer may reload plugins, changing the list
    private static bool _inPass;                  // PeekMessageW can be entered again by a timer that pumps messages: that pass waits
    private static IHook<PeekMessageFn>? _hook;
    private static readonly Logger Log = new("MainThread");

    /// <summary>
    /// Runs <paramref name="action"/> on the main thread at most every <paramref name="interval"/>, until the plugin that
    /// registered it is reverted or reloaded.
    /// </summary>
    public static void Every(TimeSpan interval, Action action)
    {
        Patches.RequireOwner();
        if (_hook == null) Install();
        var what = $"{Patches.Owner} timer {action.Method.DeclaringType?.FullName}.{action.Method.Name}";
        var timer = new Timer(action, (long)interval.TotalMilliseconds, Breadcrumb.Label(what), what);
        Timers.Add(timer);
        Patches.Record(() => Timers.Remove(timer));
    }

    private static void Install()
    {
        var owner = Patches.Owner;
        Patches.Owner = "HOI4ModLoader"; // shared by all plugins, so not reverted with the first one
        try
        {
            var peek = NativeLibrary.GetExport(NativeLibrary.Load("user32.dll"), "PeekMessageW");
            _hook = Patches.Hook<PeekMessageFn>(peek, (msg, hwnd, min, max, remove) =>
            {
                var result = _hook!.OriginalFunction(msg, hwnd, min, max, remove);
                if (Environment.CurrentManagedThreadId == Id) Log.Guard("timers", Tick);
                return result;
            });
        }
        finally
        {
            Patches.Owner = owner;
        }
    }

    private static void Tick()
    {
        Log.Guard("game tracking", Game.Track); // first, so a loaded save resets per-game state before timers run
        var now = Environment.TickCount64;
        var due = false; // most ticks have nothing due: skip copying the list
        foreach (var timer in Timers)
            if (now >= timer.Next) { due = true; break; }
        if (!due || _inPass) return;
        _inPass = true;
        try
        {
            Due.Clear();
            Due.AddRange(Timers);
            foreach (var timer in Due)
            {
                if (now < timer.Next || !Timers.Contains(timer)) continue; // removed since the pass began: a timer may reload plugins
                timer.Next = now + timer.IntervalMs;
                var crumb = Breadcrumb.Enter(timer.Label);
                try { timer.Action(); }
                catch (Exception e) { Log.Once(timer.What, e); } // in full the first time, then once a minute how often it repeated
                finally { Breadcrumb.Leave(crumb); }
            }
        }
        finally { _inPass = false; }
    }

    private sealed class Timer(Action action, long intervalMs, nint label, string what)
    {
        public Action Action { get; } = action;
        public long IntervalMs { get; } = intervalMs;
        public nint Label { get; } = label;
        public string What { get; } = what;
        public long Next;
    }
}
