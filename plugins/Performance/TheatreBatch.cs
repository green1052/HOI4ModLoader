using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The game's theatre manager can bundle its work: between its BeginBundle and EndBundle the changes to provinces
/// pile up, and the theatres are rebuilt once at the end instead of after every change. An event fired at once, an
/// event option chosen, and three calls of a peace conference that hand provinces over (an occupation returned
/// between two countries, a state's occupation returned, a state's controller set) run inside such a bundle, on
/// the main thread. While a bundle is being closed, the game state is not there, or the manager's two counters are
/// out of range or say it is locked, the game's own code runs as it is.
/// The same three calls, and the conference's ApplyTreaty, also keep what they ask of the enemies' areas: the
/// rebuild of the areas marked dirty, which a province's new controller asks for each time, waits on the thread
/// until the outermost of these ends and then runs once; before the conference's on-actions, and before the
/// theatres are made over at a bundle's end, it runs first.
/// </summary>
internal sealed unsafe class TheatreBatch
{
    [Function(CallingConventions.Microsoft)] internal delegate void EventFn(nint evt, nint scope);
    [Function(CallingConventions.Microsoft)] internal delegate nint OptionFn(nint command, nint a2, nint a3, nint a4);
    [Function(CallingConventions.Microsoft)] internal delegate void ReturnOccupationFn(nint tagA, byte flagA, nint tagB, byte flagB);
    [Function(CallingConventions.Microsoft)] internal delegate void StateReturnOccupationFn(nint state, nint tag, byte flag);
    [Function(CallingConventions.Microsoft)] internal delegate void SetControllerFn(nint state, uint tag, byte updateProvinces, byte flag);
    [Function(CallingConventions.Microsoft)] internal delegate void NothingFn();
    [Function(CallingConventions.Microsoft)] internal delegate void ConferenceFn(nint conference);

    /// <summary>The manager's two counters: each a count with a byte at +5 that says the manager is locked.</summary>
    internal readonly record struct Counters(nint First, nint Second);

    // Where EndBundle reads a counter (mov reg,[rip+disp]; dec reg) within its first 0x28 bytes, BeginBundle raises it (inc dword [rip+disp]) within 0x80 bytes, and the byte that says the manager is locked.
    private const int Locked = 5, MostBundled = 4096;

    internal static Counters Bundle;
    /// <summary>The thread the plugins load on: the game's main thread.</summary>
    internal static uint MainThread;
    /// <summary>The slot holding the game state.</summary>
    internal static nint GameState;
    /// <summary>While EndBundle runs on this thread: nothing it calls may open a bundle, since the counters are being closed.</summary>
    [ThreadStatic] internal static bool InEnd;

    private static delegate* unmanaged<void> _begin, _end;
    private IHook<EventFn>? _event;
    private IHook<OptionFn>? _option;
    private IHook<ReturnOccupationFn>? _returnOccupation;
    private IHook<StateReturnOccupationFn>? _stateReturnOccupation;
    private IHook<SetControllerFn>? _setController;
    private IHook<ConferenceFn>? _treaty, _actions;

    /// <summary>The rebuild's own hook, for the scope helpers that run what was kept.</summary>
    private static IHook<NothingFn>? _rebuild;

    /// <summary>What the thread keeps of the enemies' areas' rebuild: made on a thread once it has a scope to enter.</summary>
    [ThreadStatic] private static Defer? _defer;
    /// <summary>Whether the rebuild is kept at all (its hook is in).</summary>
    private static bool _areas;

    internal void Install(Logger log) => Part.Try(log, "the theatre bundle", () =>
    {
        var begin = Sig.Find(Signatures.TheatreBeginBundle);
        var end = Sig.Find(Signatures.TheatreEndBundle);
        Bundle = Read(begin, end);
        if (!Image.Game.InData(Bundle.First, 8) || !Image.Game.InData(Bundle.Second, 8))
            throw new InvalidOperationException("the theatre manager's counters are not in the game's data");
        GameState = (TriggerJit.Game ?? JitLayout.Resolve()).GameState;
        MainThread = Kernel.GetCurrentThreadId();
        _begin = (delegate* unmanaged<void>)begin;
        _end = (delegate* unmanaged<void>)end;
        _event = Patches.Hook<EventFn>(Sig.Find(Signatures.EventExecImmediate), Event);
        _option = Patches.Hook<OptionFn>(Sig.Find(Signatures.SelectEventOption), Option);
        _returnOccupation = Patches.Hook<ReturnOccupationFn>(Sig.Find(Signatures.PeaceReturnOccupation), ReturnOccupation);
        _stateReturnOccupation = Patches.Hook<StateReturnOccupationFn>(Sig.Find(Signatures.StateReturnOccupation), StateReturnOccupation);
        _setController = Patches.Hook<SetControllerFn>(Sig.Find(Signatures.StateSetController), SetController);
    });

    /// <summary>
    /// Installs what keeps the enemies' areas' rebuild: the rebuild itself first, then the peace conference whose
    /// treaty asks for it over its handovers. It comes after the bundle: the bundle's closures run what was kept first.
    /// </summary>
    internal void InstallAreas(Logger log) => Part.Try(log, "the enemies' areas' rebuild", () =>
    {
        var treaty = Sig.Find(Signatures.PeaceApplyTreaty);
        var actions = Sig.Find(Signatures.PeaceOnActions);
        Applies(treaty, actions);
        _rebuild = Patches.Hook<NothingFn>(Sig.Find(Signatures.EnemiesRebuildDirty), Rebuild);
        _treaty = Patches.Hook<ConferenceFn>(treaty, Treaty);
        _actions = Patches.Hook<ConferenceFn>(actions, Actions);
        _areas = true;
    });

    /// <summary>Whether the treaty's code fires the conference's on-actions: throws when it does not.</summary>
    internal static void Applies(nint treaty, nint actions)
    {
        var code = (byte*)treaty;
        for (var i = 0; i + 5 <= 0xE80; i++)
            if (code[i] == 0xE8 && treaty + i + 5 + *(int*)(code + i + 1) == actions) return;
        throw new InvalidOperationException("the peace conference's treaty does not fire its on-actions");
    }

    private static void Rebuild()
    {
        if (_defer == null || !_defer.Keep()) _rebuild!.OriginalFunction();
    }

    private void Treaty(nint conference)
    {
        if (!_areas)
        {
            _treaty!.OriginalFunction(conference);
            return;
        }
        (_defer ??= new Defer()).Enter();
        try { _treaty!.OriginalFunction(conference); }
        finally { _defer.Leave(Rebuild); }
    }

    private void Actions(nint conference)
    {
        if (_areas && _defer != null) _defer.Flush(Rebuild);
        _actions!.OriginalFunction(conference);
    }

    /// <summary>The body with what it asks of the enemies' areas kept until it is over; without the rebuild, the body alone.</summary>
    private static void Deferred(Action body)
    {
        if (!_areas)
        {
            body();
            return;
        }
        (_defer ??= new Defer()).Enter();
        try { body(); }
        finally { _defer.Leave(Rebuild); }
    }

    /// <summary>
    /// The manager's two counters as EndBundle lowers them within its first 0x28 bytes (mov reg,[rip+disp]; dec reg)
    /// and BeginBundle raises them (inc dword [rip+disp] within 0x80 bytes). Throws when the game's code is not shaped
    /// that way.
    /// </summary>
    internal static Counters Read(nint begin, nint end)
    {
        static bool Is(byte* at, int offset, params byte[] opcode)
        {
            for (var i = 0; i < opcode.Length; i++)
                if (at[offset + i] != opcode[i]) return false;
            return true;
        }
        var code = (byte*)end;
        nint first = 0, second = 0;
        for (var i = 0; i + 8 <= 0x28; i++)
        {
            if (first == 0 && Is(code, i, 0x8B, 0x0D) && Is(code, i + 6, 0xFF, 0xC9)) first = end + i + 6 + *(int*)(code + i + 2);
            else if (second == 0 && Is(code, i, 0x8B, 0x05) && Is(code, i + 6, 0xFF, 0xC8)) second = end + i + 6 + *(int*)(code + i + 2);
        }
        var raises = 0;
        var raisesCode = (byte*)begin;
        for (var i = 0; i + 6 <= 0x80; i++)
        {
            if (!Is(raisesCode, i, 0xFF, 0x05)) continue;
            var target = begin + i + 6 + *(int*)(raisesCode + i + 2);
            if (target == first) raises |= 1;
            if (target == second) raises |= 2;
        }
        if (first == 0 || second == 0 || first == second || raises != 3) throw new InvalidOperationException("the theatre manager's EndBundle and BeginBundle do not lower and raise the same two counters");
        return new Counters(first, second);
    }

    /// <summary>
    /// Whether a bundle may be opened: on the main thread, outside EndBundle, with the game state there and both
    /// counters in range and not locked.
    /// </summary>
    internal static bool CanEnter(uint thread)
    {
        if (thread != MainThread || InEnd || GameState == 0 || *(nint*)GameState == 0) return false;
        var first = *(int*)Bundle.First;
        var second = *(int*)Bundle.Second;
        if (first < 0 || first > MostBundled || second < 0 || second > MostBundled) return false;
        return *(byte*)(Bundle.First + Locked) == 0 && *(byte*)(Bundle.Second + Locked) == 0;
    }

    private static void Bundled(Action body)
    {
        if (!CanEnter(Kernel.GetCurrentThreadId()))
        {
            body();
            return;
        }
        _begin();
        try { body(); }
        finally { Close(); }
    }

    /// <summary>
    /// EndBundle, with the thread marked so that nothing it calls opens a bundle of its own. When the theatres are
    /// about to be made over (a counter down to its last bundle), what the thread still keeps of the enemies' areas
    /// runs first: the theatres are made over the areas.
    /// </summary>
    private static void Close()
    {
        try
        {
            if (_areas && _defer != null && (*(int*)Bundle.First <= 1 || *(int*)Bundle.Second <= 1)) _defer.Flush(Rebuild);
        }
        finally
        {
            InEnd = true;
            try { _end(); }
            finally { InEnd = false; }
        }
    }

    private void Event(nint evt, nint scope) => Bundled(() => _event!.OriginalFunction(evt, scope));

    private nint Option(nint command, nint a2, nint a3, nint a4)
    {
        if (!CanEnter(Kernel.GetCurrentThreadId())) return _option!.OriginalFunction(command, a2, a3, a4);
        _begin();
        try { return _option!.OriginalFunction(command, a2, a3, a4); }
        finally { Close(); }
    }

    private void ReturnOccupation(nint tagA, byte flagA, nint tagB, byte flagB) =>
        Bundled(() => Deferred(() => _returnOccupation!.OriginalFunction(tagA, flagA, tagB, flagB)));

    private void StateReturnOccupation(nint state, nint tag, byte flag) =>
        Bundled(() => Deferred(() => _stateReturnOccupation!.OriginalFunction(state, tag, flag)));

    private void SetController(nint state, uint tag, byte updateProvinces, byte flag) =>
        Bundled(() => Deferred(() => _setController!.OriginalFunction(state, tag, updateProvinces, flag)));

    /// <summary>
    /// What a thread keeps of a work asked for again and again while scopes are open on it: the first ask inside a
    /// scope is kept, the others with it, and the kept work runs once when the outermost scope ends, or when it is
    /// asked for before that. An ask outside every scope, or made while the kept work runs, is done at once.
    /// </summary>
    internal sealed class Defer
    {
        private int _depth;
        private bool _kept, _running;

        /// <summary>Opens a scope.</summary>
        internal void Enter() => _depth++;

        /// <summary>Keeps the work while a scope is open and the kept work is not running: true when it is kept.</summary>
        internal bool Keep()
        {
            if (_running || _depth == 0) return false;
            _kept = true;
            return true;
        }

        /// <summary>Closes a scope; when the outermost one ends with work kept, the work runs now.</summary>
        internal void Leave(Action work)
        {
            if (_depth == 0) return;
            if (--_depth == 0) Flush(work);
        }

        /// <summary>Runs the kept work now, if there is one and it is not running: true when it ran.</summary>
        internal bool Flush(Action work)
        {
            if (!_kept || _running) return false;
            _kept = false;
            _running = true;
            try { work(); }
            finally { _running = false; }
            return true;
        }
    }
}
