using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// An offsite building effect adds its levels one at a time, and each level asks for the owner's trade to be updated;
/// in a loop over states or countries (an on-action's firing, a for-each-scope effect) the same state is asked for again
/// and again. While the thread is in such a loop and in the offsite building's effect, the asks wait on the thread's
/// list instead, once per state, and run once when the outermost loop ends. An ask from anywhere else runs what waits
/// first and then itself. Most 64 wait: one more runs them first. A loop that ends by an exception drops its list.
/// </summary>
internal sealed unsafe class TradeCoalescer
{
    [Function(CallingConventions.Microsoft)] internal delegate void UpdateFn(nint state);
    [Function(CallingConventions.Microsoft)] internal delegate void FireFn(nint manager, nint onAction, nint scope, byte ignoreGameRunning);
    [Function(CallingConventions.Microsoft)] internal delegate void ExecuteFn(nint effect, nint scope);

    /// <summary>An effect's vtable slot of its own execution; slot 12 is CEffect::Execute, which calls it.</summary>
    internal const int Own = 13;

    private IHook<UpdateFn>? _update;
    private IHook<FireFn>? _fire;
    private IHook<ExecuteFn>? _forEach, _offsite;
    private static Action<nint>? _run;
    private static nint _offsiteTable, _offsiteRun;
    [ThreadStatic] private static Queue? _thread;

    /// <summary>The calling thread's list.</summary>
    internal static Queue Current => _thread ??= new();

    /// <summary>Whether asks can wait: the update is hooked and so is a loop.</summary>
    private bool Active => _run != null && (_fire != null || _forEach != null);

    /// <summary>
    /// Installs the list: without the trade update's hook nothing else is hooked; the loops and the offsite building's
    /// effect are each hooked on their own, and the list waits only while a loop is hooked.
    /// </summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the trade updates' list", () =>
        {
            _update = Patches.Hook<UpdateFn>(Sig.Find(Signatures.UpdateCountryTrade), Update);
            _run = s => _update!.OriginalFunction(s);
        });
        if (_run == null) return;
        Part.Try(log, "the on-actions' trade list", () => _fire = Patches.Hook<FireFn>(Sig.Find(Signatures.OnActionsFire), Fire));
        Part.Try(log, "the for-each loops' trade list", () => _forEach = Patches.Hook<ExecuteFn>(Sig.Pointer(Sig.VTable(Signatures.ForEachScopeEffectClass) + Own * 8), ForEach));
        Part.Try(log, "the offsite building's trade list", () =>
        {
            _offsiteTable = Sig.VTable(Signatures.OffsiteBuildingEffectClass);
            _offsiteRun = Sig.Pointer(_offsiteTable + Own * 8);
            _offsite = Patches.Hook<ExecuteFn>(_offsiteRun, Offsite);
        });
    }

    private void Update(nint state)
    {
        if (!Active)
        {
            _update!.OriginalFunction(state);
            return;
        }
        Current.Ask(state, _run!);
    }

    private void Fire(nint manager, nint onAction, nint scope, byte ignoreGameRunning)
    {
        if (!Active)
        {
            _fire!.OriginalFunction(manager, onAction, scope, ignoreGameRunning);
            return;
        }
        var list = Current;
        var normally = false;
        list.Depth++;
        try { _fire!.OriginalFunction(manager, onAction, scope, ignoreGameRunning); normally = true; }
        finally { list.Leave(normally, _run!); }
    }

    private void ForEach(nint effect, nint scope)
    {
        if (!Active)
        {
            _forEach!.OriginalFunction(effect, scope);
            return;
        }
        var list = Current;
        var normally = false;
        list.Depth++;
        try { _forEach!.OriginalFunction(effect, scope); normally = true; }
        finally { list.Leave(normally, _run!); }
    }

    private void Offsite(nint effect, nint scope)
    {
        var list = Current;
        list.Offsite++;
        try { _offsite!.OriginalFunction(effect, scope); }
        finally { if (list.Offsite > 0) list.Offsite--; }
    }

    /// <summary>
    /// Whether the effect is the offsite building's: its vtable is the one resolved, or its vtable's slot 13 is the
    /// offsite building's own execution.
    /// </summary>
    internal static bool IsOffsite(nint effect, nint table, nint run)
    {
        if (effect == 0 || run == 0) return false;
        var vtable = *(nint*)effect;
        if (vtable < 0x10000) return false;
        return vtable == table || *(nint*)(vtable + Own * 8) == run;
    }

    /// <summary>Runs the calling thread's waiting trade updates; nothing while none wait or the list is not there.</summary>
    internal static void Flush()
    {
        if (_run != null) Current.Flush(_run);
    }

    /// <summary>
    /// Before an effect runs: the waiting trade updates run first, unless it is the offsite building's, whose own
    /// execution keeps them waiting. An effect's execution (EffectChain) calls this first.
    /// </summary>
    internal static void Effect(nint effect)
    {
        if (!IsOffsite(effect, _offsiteTable, _offsiteRun)) Flush();
    }

    /// <summary>
    /// One thread's list: how many loops the thread is in, how many offsite building's effects, whether the list is
    /// being run, and up to 64 waiting states.
    /// </summary>
    internal sealed class Queue
    {
        /// <summary>How many states wait at most; one more runs them first.</summary>
        internal const int Capacity = 64;

        /// <summary>How many loops (an on-action's firing, a for-each effect) the thread is in.</summary>
        internal int Depth;
        /// <summary>How many offsite building's effects the thread is in: only inside them do asks wait.</summary>
        internal int Offsite;

        private bool _flushing;
        private readonly nint[] _waiting = new nint[Capacity];

        /// <summary>How many states wait.</summary>
        internal int Count { get; private set; }

        /// <summary>
        /// An ask for a state's trade update, in place of the game's call: inside a loop and the offsite building's
        /// effect it waits unless the state already does; otherwise what waits runs first, then the ask itself.
        /// </summary>
        internal void Ask(nint state, Action<nint> update)
        {
            if (state == 0 || Depth == 0 || Offsite == 0 || _flushing)
            {
                if (Count > 0) Flush(update);
                update(state);
                return;
            }
            for (var i = 0; i < Count; i++)
                if (_waiting[i] == state) return;
            if (Count >= Capacity) Flush(update);
            _waiting[Count++] = state;
        }

        /// <summary>Runs the waiting states once each, in their order; an ask made meanwhile runs at once.</summary>
        internal void Flush(Action<nint> update)
        {
            if (Count == 0 || _flushing) return;
            Span<nint> local = stackalloc nint[Capacity];
            var n = Count;
            new ReadOnlySpan<nint>(_waiting, 0, n).CopyTo(local);
            Count = 0;
            _flushing = true;
            try { for (var i = 0; i < n; i++) update(local[i]); }
            finally { _flushing = false; }
        }

        /// <summary>
        /// Leaving a loop: when the outermost one is left the waiting states run; when it ends by an exception they
        /// are dropped instead, so the game is not asked during the unwinding.
        /// </summary>
        internal void Leave(bool normally, Action<nint> update)
        {
            if (--Depth != 0) return;
            if (normally) Flush(update);
            else Count = 0;
        }
    }
}
