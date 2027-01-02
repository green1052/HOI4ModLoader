using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A trigger's evaluation: whether the scope is one the trigger wants, then the trigger's own evaluation under the
/// temporary variable map's guard. The game's scope check is asked only when the four kinds most triggers want (a
/// state, a country, and two objects) do not answer; the guard is made and dropped without their calls when the
/// map is taken already, and dropped without its call otherwise (it is no effect's, so it only releases the map).
/// The profiler or the trigger log on, or a scope the trigger does not want, is the game's own function. The
/// trade updates the coalescer holds run first, as the game's effects make them.
/// </summary>
internal sealed unsafe class TriggerGuard
{
    [Function(CallingConventions.Microsoft)] internal delegate byte EvaluateFn(nint trigger, nint scope);

    // A scope: its state's number (+0xA8), its tag (+8) and two objects (+0x60, +0x48); a trigger's vtable: slot 14 the
    // scopes it wants, slot 22 its evaluation. The thread's context: the flag of a map taken (+0x28).
    private const int State = 0xA8, Tag = 0x08, Object60 = 0x60, Object48 = 0x48, Scopes = 14, Run = 22, Taken = 0x28, GuardSize = 0x20;

    private IHook<EvaluateFn>? _hook;
    /// <summary>The scope check (trigger, scope) -> whether the scope is allowed, and the guard's constructor (guard, scope, whether an effect) -> guard, both as the evaluation calls them.</summary>
    internal static delegate* unmanaged<nint, nint, byte> CheckScope;
    internal static delegate* unmanaged<nint, nint, byte, nint> GuardConstructor;
    /// <summary>The profiler's and the trigger log's flags, and the slot of the thread storage, as the triggers' layout has them.</summary>
    internal static nint ProfilingFlag, TriggerLog, TlsIndex;

    internal void Install(Logger log) => Part.Try(log, "the triggers' evaluation under the map's guard", () =>
    {
        var game = TriggerJit.Game ?? JitLayout.Resolve();
        var at = Sig.Find(Signatures.TriggerEvaluation);
        Read(at);
        if ((nint)GuardConstructor != game.ScopeGuardConstructor) throw new InvalidOperationException("the trigger's guard is not the one the formulas make");
        ProfilingFlag = game.ProfilingFlag;
        TriggerLog = game.TriggerLogFlag;
        TlsIndex = game.TlsIndex;
        _hook = Patches.Hook<EvaluateFn>(at, Evaluate);
    });

    /// <summary>The two calls the evaluation makes first: the scope check at +0x4B and the guard's constructor at +0x62.</summary>
    internal static void Read(nint at)
    {
        static nint Callee(nint a, int offset)
        {
            if (*(byte*)(a + offset) != 0xE8) throw new InvalidOperationException($"the trigger's evaluation does not call at +{offset:X}");
            return a + offset + 5 + *(int*)(a + offset + 1);
        }
        CheckScope = (delegate* unmanaged<nint, nint, byte>)Callee(at, 0x4B);
        GuardConstructor = (delegate* unmanaged<nint, nint, byte, nint>)Callee(at, 0x62);
    }

    private byte Evaluate(nint trigger, nint scope)
    {
        TradeCoalescer.Flush();
        return Fast(trigger, scope, TlsIndex != 0 ? (*(nint**)(Instructions.ThreadBlock() + 0x58))[(uint)*(nint*)TlsIndex] : 0, out var result) ? result : _hook!.OriginalFunction(trigger, scope);
    }

    /// <summary>
    /// The trigger's answer in <paramref name="result"/> for the thread's <paramref name="storage"/>: false when the
    /// game's own function has to say.
    /// </summary>
    internal static bool Fast(nint trigger, nint scope, nint storage, out byte result)
    {
        result = 0;
        if (ProfilingFlag != 0 && *(byte*)ProfilingFlag != 0 || TriggerLog != 0 && *(byte*)TriggerLog != 0) return false;
        var table = *(nint**)trigger;
        var wanted = ((delegate* unmanaged<nint, uint>)table[Scopes])(trigger);
        if (wanted != 0)
        {
            var ok = (wanted & 2) != 0 && *(int*)(scope + State) > 0 || (wanted & 4) != 0 && *(int*)(scope + Tag) > 0 ||
                (wanted & 0x10) != 0 && *(nint*)(scope + Object60) != 0 || (wanted & 0x40) != 0 && *(nint*)(scope + Object48) != 0;
            if (!ok && CheckScope(trigger, scope) == 0) return false;
        }
        var run = (delegate* unmanaged<nint, nint, byte>)table[Run];
        // A map taken already: no guard at all.
        if (*(byte*)(storage + Taken) != 0)
        {
            result = run(trigger, scope);
            return true;
        }
        var guard = stackalloc byte[GuardSize];
        new Span<byte>(guard, GuardSize).Clear();
        GuardConstructor((nint)guard, scope, 0);
        result = run(trigger, scope);
        // The guard is no effect's: dropping it only releases the map it took.
        if (guard[0] != 0) *(byte*)(storage + Taken) = 0;
        return true;
    }
}
