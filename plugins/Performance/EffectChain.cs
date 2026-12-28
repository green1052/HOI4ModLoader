using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// An effect's execution goes through a chain of checks: a profile region is named after the effect, the game state
/// is asked whether effects may run at all, the scope is checked against the effect's wanted scopes through a
/// call, and a scope guard is made and destroyed around the effect's own execution. Here the common path is
/// shorter: the three scope kinds most effects want (a state, a country, any object) are looked at in the scope
/// itself, a guard is made only when the thread has none, and a guard with nothing to write back is dropped by
/// clearing the thread's flag. Under the profiler or the effect log, while the game state forbids effects, or for
/// a scope the three do not cover, the game's own code runs as it is. A list of effects runs each child's
/// execution directly.
/// </summary>
internal sealed unsafe class EffectChain
{
    [Function(CallingConventions.Microsoft)] internal delegate void ExecuteFn(nint effect, nint scope);

    /// <summary>
    /// What CEffect::Execute checks and calls, read from its code: the scope check, the scope guard's constructor
    /// (the one the formulas' evaluation makes too) and the effect log's flag.
    /// </summary>
    internal readonly record struct Parts(nint ScopeCheck, nint GuardConstructor, nint EffectLog);

    // The game state's byte that forbids effects (+0xA3A); in a scope the state (+0xA8), the country tag (+8) and the object (+0x48); the guard flag in the thread's context (+0x28); an effect's vtable slots of the wanted scopes (19) and of its own execution (13); a list's children (+8, count +0x14).
    private const int Forbidden = 0xA3A, StateId = 0xA8, CountryTag = 0x08, Object = 0x48, GuardFlag = 0x28, Scopes = 19, Run = 13, Children = 0x08, ChildCount = 0x14, GuardSize = 0x20;
    // In CEffect::Execute: the scope check's call after mov rdx,rdi; mov rcx,rbx, and the guard's after mov r8b,1; mov rdx,rdi; lea rcx,[rbp+28h]; then the effect log's cmp byte [rip+disp],0 within three bytes of the call's end.
    private static readonly byte[] ScopeCheckCall = [0x48, 0x8B, 0xD7, 0x48, 0x8B, 0xCB, 0xE8];
    private static readonly byte[] GuardCall = [0x41, 0xB0, 0x01, 0x48, 0x8B, 0xD7, 0x48, 0x8D, 0x4D, 0x28, 0xE8];

    internal static nint GameState, TlsIndex;
    private static JitLayout _game = null!;
    private static Parts _parts;
    private static nint _address;
    private static delegate* unmanaged<nint, nint, byte, nint> _guardConstructor;
    private static delegate* unmanaged<nint, void> _guardDestructor;
    private IHook<ExecuteFn>? _execute;

    internal void Install(Logger log) => Part.Try(log, "the effects' execution", () =>
    {
        _game = TriggerJit.Game ?? JitLayout.Resolve();
        _address = Sig.Find(Signatures.EffectExecute);
        _parts = Read(_address, _game.ScopeGuardConstructor);
        GameState = _game.GameState;
        TlsIndex = _game.TlsIndex;
        _guardConstructor = (delegate* unmanaged<nint, nint, byte, nint>)_game.ScopeGuardConstructor;
        _guardDestructor = (delegate* unmanaged<nint, void>)_game.ScopeGuardDestructor;
        _execute = Patches.Hook<ExecuteFn>(_address, Execute);
        Patches.Hook<ExecuteFn>(Sig.Find(Signatures.ScriptedEffectList), List);
    });

    /// <summary>
    /// What CEffect::Execute calls, as its bytes show it: the scope check, the guard's constructor (it must be the one
    /// <paramref name="guardConstructor"/> names) and, right after that call, the effect log's flag. Throws when the
    /// game's code is not shaped that way.
    /// </summary>
    internal static Parts Read(nint execute, nint guardConstructor)
    {
        static int Sequence(ReadOnlySpan<byte> code, byte[] sequence)
        {
            var at = code.IndexOf(sequence);
            if (at < 0) throw new InvalidOperationException($"the game's CEffect::Execute does not contain {Convert.ToHexString(sequence)}");
            return at;
        }
        var code = new ReadOnlySpan<byte>((void*)execute, 0x280);
        var scopeCheckAt = Sequence(code, ScopeCheckCall);
        var scopeCheck = Callee(execute, code, scopeCheckAt + ScopeCheckCall.Length);
        var guardAt = Sequence(code, GuardCall);
        if (Callee(execute, code, guardAt + GuardCall.Length) != guardConstructor) throw new InvalidOperationException("the effect's scope guard is not the one the formulas make");
        nint log = 0;
        for (var d = GuardCall.Length + 4; d <= GuardCall.Length + 6 && log == 0; d++)
        {
            var p = guardAt + d;
            if (code[p] == 0x80 && code[p + 1] == 0x3D && code[p + 6] == 0) log = execute + p + 7 + MemoryMarshal.Read<int>(code[(p + 2)..]);
        }
        if (log == 0) throw new InvalidOperationException("the game's CEffect::Execute does not read the effect log's flag after the scope guard");
        return new Parts(scopeCheck, guardConstructor, log);

        // The target of the call whose four displacement bytes begin at <paramref name="dispensation"/>: the next instruction plus the displacement.
        static nint Callee(nint at, ReadOnlySpan<byte> code, int displacement) => at + displacement + 4 + MemoryMarshal.Read<int>(code[displacement..]);
    }

    /// <summary>
    /// Whether the scope is one of the three kinds an effect wants most, by the wanted scopes' bits: a state (2),
    /// a country (4), or any object (0x40). False leaves the question to the game's own check.
    /// </summary>
    internal static bool ScopeMatches(uint wanted, nint scope) =>
        (wanted & 2) != 0 && *(int*)(scope + StateId) > 0 || (wanted & 4) != 0 && *(int*)(scope + CountryTag) > 0
        || (wanted & 0x40) != 0 && *(nint*)(scope + Object) != 0;

    private void Execute(nint effect, nint scope)
    {
        TradeCoalescer.Effect(effect);
        var state = GameState != 0 ? *(nint*)GameState : 0;
        if (effect == 0 || scope == 0 || state == 0 || TlsIndex == 0 || *(byte*)_game.ProfilingFlag != 0 || *(byte*)_parts.EffectLog != 0 || *(byte*)(state + Forbidden) != 0)
        {
            _execute!.OriginalFunction(effect, scope);
            return;
        }
        var table = *(nint**)effect;
        var wanted = ((delegate* unmanaged<nint, uint>)table[Scopes])(effect);
        if (wanted != 0 && !ScopeMatches(wanted, scope) && ((delegate* unmanaged<nint, nint, byte>)_parts.ScopeCheck)(effect, scope) == 0)
        {
            _execute!.OriginalFunction(effect, scope);
            return;
        }
        var run = (delegate* unmanaged<nint, nint, void>)table[Run];
        var context = (*(nint**)(Instructions.ThreadBlock() + 0x58))[*(int*)TlsIndex];
        if (*(byte*)(context + GuardFlag) != 0)
        {
            run(effect, scope);
            return;
        }
        var guard = stackalloc byte[GuardSize];
        new Span<byte>(guard, GuardSize).Clear();
        _guardConstructor((nint)guard, scope, 1);
        run(effect, scope);
        if (guard[0] == 0) return;
        if (*(long*)(guard + 8) == 0) *(byte*)(context + GuardFlag) = 0;
        else _guardDestructor((nint)guard);
    }

    private void List(nint list, nint scope)
    {
        var count = *(int*)(list + ChildCount);
        if (count <= 0) return;
        var children = *(nint*)(list + Children);
        for (var i = 0; i < count; i++)
        {
            var child = *(nint*)(children + i * 8);
            var execute = (*(nint**)child)[12];
            if (execute == _address) Execute(child, scope);
            else ((delegate* unmanaged<nint, nint, void>)execute)(child, scope);
        }
    }
}
