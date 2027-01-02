using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A trigger's evaluation on made-up data: the four scope kinds answered without the game's check, the guard made,
/// run and released without the destructor, no guard when a map is taken already, and what goes to the game's own
/// function; and the game's function as the installed game has it.
/// </summary>
public unsafe class TriggerGuardTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private static int _runs, _checks, _guards;
    private static byte _guardTook = 1;

    [UnmanagedCallersOnly] private static uint Wanted(nint trigger) => *(uint*)(trigger + 0x100);
    [UnmanagedCallersOnly] private static byte Run(nint trigger, nint scope) { _runs++; return *(byte*)(trigger + 0x104); }
    [UnmanagedCallersOnly] private static byte CheckScope(nint trigger, nint scope) { _checks++; return *(byte*)(trigger + 0x105); }
    [UnmanagedCallersOnly] private static nint Guard(nint guard, nint scope, byte isEffect) { _guards++; *(byte*)(guard + 1) = isEffect; *(byte*)guard = _guardTook; return guard; }

    /// <summary>A trigger with its vtable (slot 14 the wanted scopes, slot 22 the evaluation), a scope and the thread's context.</summary>
    private sealed class World : IDisposable
    {
        private readonly nint _m = (nint)NativeMemory.AllocZeroed((nuint)0x1000);
        internal readonly nint Trigger, Scope, Storage, Profiler, Log;
        private readonly nint _table = (nint)NativeMemory.AllocZeroed((nuint)(0x100));

        internal World()
        {
            Trigger = _m + 0x100;
            Scope = _m + 0x400;
            Storage = _m + 0x800;
            Profiler = _m + 0xA00;
            Log = _m + 0xA08;
            *(nint*)Trigger = _table;
            ((nint*)_table)[14] = (nint)(delegate* unmanaged<nint, uint>)&Wanted;
            ((nint*)_table)[22] = (nint)(delegate* unmanaged<nint, nint, byte>)&Run;
            TriggerGuard.CheckScope = &CheckScope;
            TriggerGuard.GuardConstructor = &Guard;
            TriggerGuard.ProfilingFlag = Profiler;
            TriggerGuard.TriggerLog = Log;
            _runs = _checks = _guards = 0;
            _guardTook = 1;
        }

        /// <summary>The trigger wanting <paramref name="wanted"/>, answering <paramref name="answer"/>, its scope check <paramref name="check"/>.</summary>
        internal void Arrange(uint wanted, byte answer = 1, byte check = 1)
        {
            *(uint*)(Trigger + 0x100) = wanted;
            *(byte*)(Trigger + 0x104) = answer;
            *(byte*)(Trigger + 0x105) = check;
        }

        /// <summary>The scope as a state, a country, or with its two objects.</summary>
        internal void ScopeIs(int state = 0, int tag = 0, nint object60 = 0, nint object48 = 0)
        {
            *(int*)(Scope + 0xA8) = state;
            *(int*)(Scope + 8) = tag;
            *(nint*)(Scope + 0x60) = object60;
            *(nint*)(Scope + 0x48) = object48;
        }

        internal bool Evaluate(out byte result) => TriggerGuard.Fast(Trigger, Scope, Storage, out result);

        public void Dispose() { NativeMemory.Free((void*)_m); NativeMemory.Free((void*)_table); }
    }

    [Fact]
    public void TheScopeIsAnsweredFromItsKindAndTheGuardMadeRunAndReleased()
    {
        using var w = new World();
        byte result;
        // Any scope: the guard made, the trigger run, the map released without the destructor.
        w.Arrange(0, 0);
        w.ScopeIs(state: 3);
        Assert.Equal((true, (byte)0, 1, 1), (w.Evaluate(out result), result, _runs, _guards));
        Assert.Equal((byte)0, *(byte*)(w.Storage + 0x28));                     // no map taken, none released
        Assert.Equal(0, _checks);
        // A state, a country and the two objects: each answers its bit without the game's check.
        w.Arrange(2);
        w.ScopeIs(state: 1);
        Assert.True(w.Evaluate(out result));
        Assert.Equal((2, 0), (_runs, _checks));
        w.Arrange(4);
        w.ScopeIs(tag: 5);
        Assert.True(w.Evaluate(out result));
        Assert.Equal((3, 0), (_runs, _checks));
        w.Arrange(0x10);
        w.ScopeIs(object60: 0x1234);
        Assert.True(w.Evaluate(out result));
        Assert.Equal((4, 0), (_runs, _checks));
        w.Arrange(0x40);
        w.ScopeIs(object48: 0x1234);
        Assert.True(w.Evaluate(out result));
        Assert.Equal((5, 0), (_runs, _checks));
        // Another bit, or a wanted kind the scope is not: the game's check says; refused is the game's own function.
        w.Arrange(0x80);
        Assert.True(w.Evaluate(out result));
        Assert.Equal((6, 1), (_runs, _checks));
        w.Arrange(2 | 0x80, check: 0);
        Assert.False(w.Evaluate(out result));
        Assert.Equal((6, 2), (_runs, _checks));
        // The trigger's own answer is passed on.
        w.Arrange(2, answer: 0);
        w.ScopeIs(state: 1);
        Assert.Equal((true, (byte)0), (w.Evaluate(out result), result));
    }

    [Fact]
    public void ATakenMapNeedsNoGuardAndTheFlagsSendToTheGame()
    {
        using var w = new World();
        byte result;
        // A map taken already: no guard, and the flag kept.
        w.Arrange(2, answer: 1);
        w.ScopeIs(state: 1);
        *(byte*)(w.Storage + 0x28) = 1;
        Assert.Equal((true, (byte)1, 0), (w.Evaluate(out result), result, _guards));
        Assert.Equal((byte)1, *(byte*)(w.Storage + 0x28));
        // A guard that took no map leaves the flag as it was.
        *(byte*)(w.Storage + 0x28) = 0;
        _guardTook = 0;
        Assert.True(w.Evaluate(out result));
        Assert.Equal((1, (byte)0), (_guards, *(byte*)(w.Storage + 0x28)));
        // The profiler or the trigger log on: the game's own function, nothing run.
        _guardTook = 1;
        var runs = _runs;
        *(byte*)w.Profiler = 1;
        Assert.False(w.Evaluate(out result));
        Assert.Equal(runs, _runs);
        *(byte*)w.Profiler = 0;
        *(byte*)w.Log = 1;
        Assert.False(w.Evaluate(out result));
        Assert.Equal(runs, _runs);
        *(byte*)w.Log = 0;
        Assert.True(w.Evaluate(out result));
        Assert.Equal(runs + 1, _runs);
    }

    [Fact]
    public void TheEvaluationIsWhereItsPatternSaysAndCallsTheCheckAndTheGuard()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.TriggerEvaluation)[0];
        Assert.Equal(0x595A10, at - image.Base);
        var game = JitLayout.Resolve(image);
        TriggerGuard.Read(at);
        Assert.Equal(image.Base + 0x598120, (nint)TriggerGuard.CheckScope);
        Assert.Equal(game.ScopeGuardConstructor, (nint)TriggerGuard.GuardConstructor);
        Assert.Equal(image.FindAll(Performance.Signatures.ScopeGuardConstructor)[0], (nint)TriggerGuard.GuardConstructor);
        // The game's own evaluation: the trigger's wanted scopes through vtable slot 14 in its refusal path, its run through slot 22 after the guard.
        Assert.Equal((0xFF, 0xB0), (*(byte*)(at + 0xCB), *(byte*)(at + 0xCD)));   // call [rax+0xB0]: slot 22
        Assert.Equal((0xFF, 0x70), (*(byte*)(at + 0x113), *(byte*)(at + 0x115))); // call [rdx+0x70]: slot 14
    }
}
