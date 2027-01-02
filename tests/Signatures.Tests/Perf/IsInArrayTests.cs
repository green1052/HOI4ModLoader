using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The is-in-array trigger on made-up data: an array's elements are probed by their names in the thread's temporary
/// map and the scope's map; what goes to the game's own function; and the trigger's function as the installed game
/// has it.
/// </summary>
[Collection("ScriptValues")] // with the scripted values' evaluation: it shares its statics
public unsafe class IsInArrayTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private static readonly VariableName.Fields F = new(0x48, 0x30, 0x30, 0x3C, 0x358, 0x2C8, 0x2D4, 0x484, 0x340, 0x310);
    private static nint _temporary;
    private static int _entryCalls;

    [UnmanagedCallersOnly] private static nint TempVarMap() => _temporary;
    [UnmanagedCallersOnly] private static nint Resolve(nint value, nint scope, int* a, int* b, nint p1, nint p2, nint p3, nint p4, nint p5, nint p6) => scope != 0 ? *(nint*)scope : 0;
    [UnmanagedCallersOnly] private static nint Entry(nint value, nint output, nint scope, nint index, byte fifth)
    {
        _entryCalls++;
        *(long*)output = *(byte*)(value + 9) != 0 ? *(long*)(value + 0x40) : *(long*)(value + 0x50);
        return output;
    }

    /// <summary>A trigger with its array's scripted value, its size and its target; a scope whose variable map is given.</summary>
    private sealed class Trigger : IDisposable
    {
        private readonly nint _m = (nint)NativeMemory.AllocZeroed((nuint)0x4000);
        internal readonly nint At, Array, Size, Target, Prefix, Scope;
        private readonly List<nint> _heap = [];

        internal Trigger()
        {
            At = _m + 0x100;
            Array = At + 0x58;
            Size = At + 0x128;
            Target = At + 0x1F8;
            Prefix = _m + 0x800;
            Scope = _m + 0xC00;
            ScriptValue.Entry = &Entry;
            ScriptValue.TempVarMap = &TempVarMap;
            ScriptValue.TlsIndex = 0;
            ScriptValue.Resolve = &Resolve;
            VariableName.Layout = F;
            VariableName.GameStateSlot = _m + 0x2000;
            VariableName.TagManagerSlot = _m + 0x2008;
        }

        /// <summary>An MSVC string at <paramref name="at"/>: in place up to 15 bytes, else one block of the heap.</summary>
        internal void Put(nint at, string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            if (bytes.Length <= 15) bytes.CopyTo(new Span<byte>((void*)at, bytes.Length));
            else
            {
                var block = (nint)NativeMemory.Alloc((nuint)bytes.Length);
                _heap.Add(block);
                bytes.CopyTo(new Span<byte>((void*)block, bytes.Length));
                *(nint*)at = block;
            }
            *(long*)(at + 0x10) = bytes.Length;
            *(long*)(at + 0x18) = bytes.Length <= 15 ? 15 : (long)bytes.Length;
        }

        /// <summary>The array named <paramref name="name"/> with <paramref name="count"/> elements, and the target's number.</summary>
        internal void Arrange(string name, long count, long target, bool temporaryOnly = false, bool skipTemporary = false)
        {
            new Span<byte>((void*)Array, 0xC0).Clear();
            Put(Array + 0x70, name);
            *(uint*)(Array + 0x34) = *(uint*)(Array + 0x38) = 0x4C17;
            *(byte*)(Array + 0xE) = temporaryOnly ? (byte)1 : (byte)0;
            if (skipTemporary) *(int*)(Array + 0x64) = 1;
            new Span<byte>((void*)Size, 0x50).Clear();
            *(byte*)(Size + 9) = 1;
            *(long*)(Size + 0x40) = count * 100000;
            new Span<byte>((void*)Target, 0x60).Clear();
            *(byte*)(Target + 9) = 1;
            *(long*)(Target + 0x40) = target;
        }

        /// <summary>The trigger's answer; -1 when the game's own function has to say.</summary>
        internal int Evaluate(nint scope)
        {
            _entryCalls = 0;
            return IsInArray.TryEvaluate((byte*)At, scope, out var result) ? result : -1;
        }

        public void Dispose()
        {
            NativeMemory.Free((void*)_m);
            foreach (var block in _heap) NativeMemory.Free((void*)block);
            _temporary = 0;
        }
    }

    private static ScriptValueTests.Variables Elements(string name, long first, long step, int count)
    {
        var entries = new (string, long)[count];
        for (var i = 0; i < count; i++) entries[i] = ($"{name}^{i}", first + step * i);
        return new ScriptValueTests.Variables(entries);
    }

    [Fact]
    public void EachElementsNameIsProbedInTheTemporaryMapThenTheScopes()
    {
        using var t = new Trigger();
        using var scopeMap = Elements("arr", 10, 10, 5);
        using var temporary = new ScriptValueTests.Variables(("arr^2", 99L));
        using var empty = new ScriptValueTests.Variables();
        *(nint*)t.Scope = scopeMap.Object;

        t.Arrange("arr", 5, 30);
        _temporary = empty.Object;
        Assert.Equal((1, 0), (t.Evaluate(t.Scope), _entryCalls));   // the size and the target are constants: nothing is asked
        t.Arrange("arr", 5, 55);
        Assert.Equal(0, t.Evaluate(t.Scope));
        t.Arrange("arr", 2, 30);                                      // the third element lies beyond the size
        Assert.Equal(0, t.Evaluate(t.Scope));

        // The temporary map first: what it has is that element's value, even when it is not the target; what it lacks is looked for in the scope's.
        t.Arrange("arr", 5, 30);
        _temporary = temporary.Object;
        Assert.Equal(0, t.Evaluate(t.Scope));
        t.Arrange("arr", 5, 99);
        Assert.Equal(1, t.Evaluate(t.Scope));
        Assert.Equal(1, t.Evaluate(0));                               // no scope: the temporary map alone
        t.Arrange("arr", 5, 30);
        Assert.Equal(0, t.Evaluate(0));

        // Nothing in either map: the target zero is held, anything else is not.
        *(nint*)t.Scope = empty.Object;
        t.Arrange("arr", 5, 0);
        _temporary = empty.Object;
        Assert.Equal(1, t.Evaluate(t.Scope));
        Assert.Equal(1, t.Evaluate(0));
        t.Arrange("arr", 5, 7);
        Assert.Equal(0, t.Evaluate(t.Scope));
        Assert.Equal(0, t.Evaluate(0));
        // Elements that are not the target: not held, as the game answers.
        *(nint*)t.Scope = scopeMap.Object;
        t.Arrange("arr", 5, 0);
        Assert.Equal(0, t.Evaluate(t.Scope));
        *(nint*)t.Scope = empty.Object;

        // No size: not held; with the size a constant the target is not asked, with it asked the size alone is.
        t.Arrange("arr", 0, 30);
        Assert.Equal((0, 0), (t.Evaluate(t.Scope), _entryCalls));
        *(byte*)(t.Size + 9) = 0;
        Assert.Equal((0, 1), (t.Evaluate(t.Scope), _entryCalls));

        // Temporary only: the temporary map alone; no temporary map is the game's.
        t.Arrange("arr", 5, 99, temporaryOnly: true);
        _temporary = temporary.Object;
        Assert.Equal(1, t.Evaluate(t.Scope));
        t.Arrange("arr", 5, 30, temporaryOnly: true);
        Assert.Equal(0, t.Evaluate(t.Scope));
        _temporary = 0;
        Assert.Equal(-1, t.Evaluate(t.Scope));

        // Not temporary only with a chain: the temporary map is not looked at, and may be missing.
        *(nint*)t.Scope = scopeMap.Object;
        t.Arrange("arr", 5, 99, skipTemporary: true);
        Assert.Equal(0, t.Evaluate(t.Scope));
        t.Arrange("arr", 5, 30, skipTemporary: true);
        Assert.Equal(1, t.Evaluate(t.Scope));

        // A prefix: the base's "@", a number with its fraction, then the caret.
        _temporary = empty.Object;
        t.Put(t.Prefix + 0x70, "p");
        *(byte*)(t.Prefix + 9) = 1;
        *(long*)(t.Prefix + 0x40) = 350000;
        using var scoped = Elements("arr@3_50000", 1, 0, 3);
        *(nint*)t.Scope = scoped.Object;
        t.Arrange("arr@", 3, 1);
        *(nint*)(t.Array + 0x90) = t.Prefix;
        Assert.Equal(1, t.Evaluate(t.Scope));
        *(long*)(t.Prefix + 0x40) = -1;
        Assert.Equal(-1, t.Evaluate(t.Scope));
    }

    [Fact]
    public void WhatIsNotAPlainVariableIsTheGames()
    {
        using var t = new Trigger();
        using var scopeMap = Elements("arr", 10, 10, 5);
        using var empty = new ScriptValueTests.Variables();
        *(nint*)t.Scope = scopeMap.Object;
        t.Arrange("arr", 5, 30);
        _temporary = empty.Object;
        Assert.Equal(1, t.Evaluate(t.Scope));

        var array = (byte*)t.Array;
        *(nint*)(array + 0xA8) = 1;
        Assert.Equal(-1, t.Evaluate(t.Scope));
        *(nint*)(array + 0xA8) = 0;
        array[0xA] = 1;
        Assert.Equal(-1, t.Evaluate(t.Scope));
        array[0xA] = 0;
        array[0xB] = 1;
        Assert.Equal(-1, t.Evaluate(t.Scope));
        array[0xB] = 0;
        *(nint*)(array + 0x48) = t.Target;
        Assert.Equal(-1, t.Evaluate(t.Scope));
        *(nint*)(array + 0x48) = 0;
        *(uint*)(array + 0x34) = 7;
        Assert.Equal(-1, t.Evaluate(t.Scope));
        *(uint*)(array + 0x34) = 0x4C17;
        array[9] = 1;
        Assert.Equal(-1, t.Evaluate(t.Scope));
        array[9] = 0;
        t.Put(t.Array + 0x70, new string('a', 109));
        Assert.Equal(-1, t.Evaluate(t.Scope));
        t.Put(t.Array + 0x70, "");
        Assert.Equal(-1, t.Evaluate(t.Scope));
        t.Arrange("arr", 5, 30);
        scopeMap.Dynamic(out _, "arr");
        Assert.Equal(-1, t.Evaluate(t.Scope));                       // a dynamic variable
        scopeMap.Dynamic(out _, "else");
        Assert.Equal(1, t.Evaluate(t.Scope));
    }

    [Fact]
    public void ASizeThatIsNotAConstantIsAskedThroughTheEvaluation()
    {
        using var t = new Trigger();
        using var scopeMap = Elements("arr", 1, 0, 1);
        using var empty = new ScriptValueTests.Variables();
        *(nint*)t.Scope = scopeMap.Object;
        _temporary = empty.Object;
        t.Arrange("arr", 0, 1);
        *(byte*)(t.Size + 9) = 0;
        *(long*)(t.Size + 0x50) = 3 * 100000;
        Assert.Equal((1, 1), (t.Evaluate(t.Scope), _entryCalls));
        *(byte*)(t.Target + 9) = 0;
        *(long*)(t.Target + 0x50) = 5;
        Assert.Equal((0, 2), (t.Evaluate(t.Scope), _entryCalls));
    }

    [Fact]
    public void TheTriggerIsWhereItsPatternSaysAndShapedAsTheGameHasIt()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.IsInArrayTrigger)[0];
        Assert.Equal(0x3F9D60, at - image.Base);
        // The size, the target and the array are each asked through the evaluation.
        var evaluate = image.FindAll(Performance.Signatures.ScriptedValue)[0];
        Assert.Equal(evaluate, at + 0x2F + 5 + *(int*)(at + 0x30));
        Assert.Equal(evaluate, at + 0x71 + 5 + *(int*)(at + 0x72));
        Assert.Equal(evaluate, at + 0xBD + 5 + *(int*)(at + 0xBE));
    }
}
