using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The temporary variable map's guard, made and dropped without the game's calls where they do nothing: made, it
/// is only zeroed and marked when the thread's context has a map taken already (the game's constructor asks for the
/// map, is refused, and goes through its asserts); dropped, it only releases the map (the context's flag cleared)
/// when it took one and is no effect's or has no scope map, where the game's destructor releases it through a call.
/// Otherwise the game's own functions run.
/// </summary>
internal sealed unsafe class ScopeGuard
{
    [Function(CallingConventions.Microsoft)] internal delegate nint ConstructFn(nint guard, nint scope, byte isEffect);
    [Function(CallingConventions.Microsoft)] internal delegate void DestructFn(nint guard);

    // A guard: whether it took the map (+0), whether it is an effect's (+1), the scope's map (+8) and what the destructor compares (+0x10).
    private const int Took = 0, IsEffect = 1, ScopeMap = 8, GuardSize = 0x20;
    /// <summary>The thread's context: the flag of a map taken (+0x28).</summary>
    private const int Taken = 0x28;

    private IHook<ConstructFn>? _constructor;
    private IHook<DestructFn>? _destructor;
    /// <summary>The slot of the thread storage, as the triggers' layout has it.</summary>
    internal static nint TlsIndex;

    internal void Install(Logger log) => Part.Try(log, "the temporary variable map's guard", () =>
    {
        var game = TriggerJit.Game ?? JitLayout.Resolve();
        var construct = Sig.Find(Signatures.ScopeGuardConstructor);
        var destruct = Sig.Find(Signatures.ScopeGuardDestructor);
        if (construct != game.ScopeGuardConstructor || destruct != game.ScopeGuardDestructor) throw new InvalidOperationException("the map's guard is not the one the formulas make");
        TlsIndex = game.TlsIndex;
        _constructor = Patches.Hook<ConstructFn>(construct, Construct);
        _destructor = Patches.Hook<DestructFn>(destruct, Destruct);
    });

    private nint Construct(nint guard, nint scope, byte isEffect) => Make(guard, isEffect, Storage(), out var made) ? made : _constructor!.OriginalFunction(guard, scope, isEffect);

    /// <summary>
    /// The guard zeroed and marked for the thread's <paramref name="storage"/>: false when the game's own constructor
    /// has to run (no map taken already). The guard takes no map then, as the game's is refused.
    /// </summary>
    internal static bool Make(nint guard, byte isEffect, nint storage, out nint made)
    {
        made = guard;
        if (*(byte*)(storage + Taken) == 0) return false;
        new Span<byte>((void*)guard, GuardSize).Clear();
        *(byte*)(guard + IsEffect) = isEffect;
        return true;
    }

    private void Destruct(nint guard)
    {
        if (!Drop(guard, Storage())) _destructor!.OriginalFunction(guard);
    }

    /// <summary>
    /// The guard dropped for the thread's <paramref name="storage"/>: false when the game's own destructor has to run.
    /// A guard that took no map is nothing; one that is no effect's, or has no scope map, only releases the map.
    /// </summary>
    internal static bool Drop(nint guard, nint storage)
    {
        if (*(byte*)guard == 0) return true;
        if (*(byte*)(guard + IsEffect) == 0 || *(long*)(guard + ScopeMap) == 0)
        {
            *(byte*)(storage + Taken) = 0;
            return true;
        }
        return false;
    }

    private static nint Storage() => TlsIndex != 0 ? (*(nint**)(Instructions.ThreadBlock() + 0x58))[(uint)*(nint*)TlsIndex] : 0;
}
