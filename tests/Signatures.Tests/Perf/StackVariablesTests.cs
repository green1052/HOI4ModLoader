using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A variable got or created and one cleared by the name built on the stack, on made-up data: the key each asks the
/// map with, the default read or evaluated, what goes to the game's own function; and the three functions as the
/// installed game has them.
/// </summary>
[Collection("ScriptValues")] // with the scripted values' evaluation: it shares its statics
public unsafe class StackVariablesTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private static readonly VariableName.Fields F = new(0x48, 0x30, 0x30, 0x3C, 0x358, 0x2C8, 0x2D4, 0x484, 0x340, 0x310);
    private static string _asked = "";
    private static long _fallback;
    private static nint _askedWith, _erasedIn;
    private static byte* _log;

    [UnmanagedCallersOnly] private static nint Resolve(nint value, nint scope, int* a, int* b, nint p1, nint p2, nint p3, nint p4, nint p5, nint p6) => scope != 0 ? *(nint*)scope : 0;
    [UnmanagedCallersOnly] private static nint GetOrIns(nint variables, nint key, long fallback)
    {
        _askedWith = variables;
        _fallback = fallback;
        return Ask(key);
    }
    [UnmanagedCallersOnly] private static void Erase(nint map, nint key) { _erasedIn = map; Ask(key); }
    [UnmanagedCallersOnly] private static nint Entry(nint value, nint output, nint scope, nint index, byte fifth) { *(long*)output = 424242; return output; }
    private static nint Ask(nint key) { _asked = Encoding.ASCII.GetString((byte*)*(long*)key, (int)*(long*)(key + 8)); return 0x1234; }

    /// <summary>A scripted variable with its prefix, index and default, and a scope whose map is given.</summary>
    private sealed class Value : IDisposable
    {
        private readonly nint _m = (nint)NativeMemory.AllocZeroed((nuint)0x4000);
        internal readonly nint At, Prefix, Index, Default, Scope, Map, Variables = 0x5678;
        private readonly List<nint> _heap = [];

        internal Value()
        {
            At = _m + 0x100;
            Prefix = _m + 0x400;
            Index = _m + 0x500;
            Default = _m + 0x600;
            Scope = _m + 0x800;
            Map = _m + 0x1000;
            _log = (byte*)_m + 0x2000;
            *(nint*)Scope = Map;
            ScriptValue.Entry = &Entry;
            ScriptValue.TempVarMap = null;
            ScriptValue.TlsIndex = 0;
            ScriptValue.Resolve = &Resolve;
            VariableName.Layout = F;
            VariableName.GameStateSlot = _m + 0x2008;
            VariableName.TagManagerSlot = _m + 0x2010;
            StackVariables.GetOrIns = &GetOrIns;
            StackVariables.Erase = &Erase;
            StackVariables.TriggerLog = (nint)_log;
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

        /// <summary>The variable anew, named <paramref name="name"/>, with its own prefix, index and default.</summary>
        internal void Arrange(string name, nint prefix = 0, nint index = 0, nint def = 0)
        {
            new Span<byte>((void*)At, 0xC0).Clear();
            Put(At + 0x70, name);
            *(nint*)(At + 0x90) = prefix;
            *(nint*)(At + 0xA0) = index;
            *(nint*)(At + 0x48) = def;
            *_log = 0;
        }

        /// <summary>A scripted value made a constant of <paramref name="number"/>; <paramref name="number"/> null: one that is not a constant.</summary>
        internal void Constant(nint at, long? number)
        {
            new Span<byte>((void*)at, 0x50).Clear();
            *(byte*)(at + 9) = number.HasValue ? (byte)1 : (byte)0;
            if (number.HasValue) *(long*)(at + 0x40) = number.Value;
        }

        /// <summary>The place the map answered with (0x1234 from the double, 0 when the game''s own function has to say).</summary>
        internal nint Get(nint scope, nint index = 0) => StackVariables.TryGetOrCreate((byte*)At, Variables, scope, (byte*)index, out var place) ? place : 0;
        internal bool Clear(nint scope, nint index = 0) => StackVariables.TryClear((byte*)At, scope, (byte*)index);

        public void Dispose()
        {
            NativeMemory.Free((void*)_m);
            foreach (var block in _heap) NativeMemory.Free((void*)block);
        }
    }

    [Fact]
    public void AVariableIsAskedForByItsBaseOrItsBuiltNameWithItsDefault()
    {
        using var v = new Value();
        v.Arrange("myvar");
        Assert.Equal(0x1234, v.Get(v.Scope));
        Assert.Equal(("myvar", 0L), (_asked, _fallback));
        Assert.Equal(v.Variables, _askedWith);

        // A default: its constant, or what it evaluates to.
        v.Constant(v.Default, 7);
        v.Arrange("myvar", def: v.Default);
        Assert.Equal(0x1234, v.Get(v.Scope));
        Assert.Equal(("myvar", 7L), (_asked, _fallback));
        v.Constant(v.Default, null);
        Assert.Equal(0x1234, v.Get(v.Scope));
        Assert.Equal(("myvar", 424242L), (_asked, _fallback));

        // An index given, or the value's own: the caret and the number, or "num".
        v.Constant(v.Index, 700000);
        v.Arrange("myvar", def: v.Default);
        Assert.Equal(0x1234, v.Get(v.Scope, v.Index));
        v.Arrange("myvar", index: v.Index, def: v.Default);
        Assert.Equal(0x1234, v.Get(v.Scope));
        Assert.Equal(("myvar^7", 424242L), (_asked, _fallback));
        *(byte*)(v.Index + 0x98) = 1;
        Assert.Equal(0x1234, v.Get(v.Scope));
        Assert.Equal("myvar^num", _asked);
        *(byte*)(v.Index + 0x98) = 0;
        v.Constant(v.Index, null);
        Assert.Equal(0x1234, v.Get(v.Scope));
        Assert.Equal("myvar^4", _asked);                                   // 424242 / 100000, as the game formats it

        // A prefix: the base's "@", a number with its fraction, before the index.
        v.Constant(v.Index, 700000);
        v.Constant(v.Prefix, 350000);
        v.Arrange("myvar@", prefix: v.Prefix, index: v.Index);
        Assert.Equal(0x1234, v.Get(v.Scope));
        Assert.Equal("myvar@3_50000^7", _asked);
        // A long base is still the game's when it is 192 bytes or more; 191 is asked for.
        v.Arrange(new string('a', 191));
        Assert.Equal(0x1234, v.Get(v.Scope));
        Assert.Equal(191, _asked.Length);
        v.Arrange(new string('a', 192));
        Assert.Equal(0, v.Get(v.Scope));
        Assert.Equal(0, v.Get(v.Scope, v.Index));
    }

    [Fact]
    public void WhatIsNotAPlainVariableIsTheGames()
    {
        using var v = new Value();
        v.Arrange("myvar");
        Assert.Equal(0x1234, v.Get(v.Scope));
        var at = (byte*)v.At;
        at[9] = 1;
        Assert.Equal(0, v.Get(v.Scope));
        at[9] = 0;
        at[0xA] = 1;
        Assert.Equal(0, v.Get(v.Scope));
        at[0xA] = 0;
        at[0xB] = 1;
        Assert.Equal(0, v.Get(v.Scope));
        at[0xB] = 0;
        v.Arrange("");
        Assert.Equal(0, v.Get(v.Scope));
        v.Constant(v.Prefix, -1);
        v.Arrange("myvar@", prefix: v.Prefix);
        Assert.Equal(0, v.Get(v.Scope));
        v.Constant(v.Prefix, null);
        v.Arrange("myvar@", prefix: v.Prefix);
        Assert.Equal(0x1234, v.Get(v.Scope));                  // a prefix that is not a constant is evaluated: 424242
        Assert.Equal("myvar@4_24242", _asked);
        v.Arrange("myvar");
        *_log = 1;
        Assert.Equal(0, v.Get(v.Scope));
        Assert.False(v.Clear(v.Scope));
        *_log = 0;
        Assert.False(StackVariables.TryGetOrCreate((byte*)v.At, 0, v.Scope, null, out _)); // no variables to ask
    }

    [Fact]
    public void AVariableIsClearedFromTheScopesMapByItsName()
    {
        using var v = new Value();
        v.Constant(v.Index, 700000);
        v.Arrange("myvar");
        Assert.True(v.Clear(v.Scope));
        Assert.Equal((v.Map, "myvar"), (_erasedIn, _asked));
        v.Arrange("myvar", index: v.Index, def: v.Default);
        Assert.True(v.Clear(v.Scope));
        Assert.Equal("myvar^7", _asked);
        // No scope, so no map: the game's.
        Assert.False(v.Clear(0));
    }

    [Fact]
    public void TheFunctionsAreWhereTheirPatternsSayAndCallEachOther()
    {
        var image = Game.Value;
        var get = image.FindAll(Performance.Signatures.GetOrCreateVariable)[0];
        var clear = image.FindAll(Performance.Signatures.ClearVariable)[0];
        var erase = image.FindAll(Performance.Signatures.VarMapClearArray)[0];
        Assert.Equal((0x58AE70L, 0x58BD10L, 0xC22710L), (get - image.Base, clear - image.Base, erase - image.Base));
        // Getting asks the name builder and the map's insert-or-get; clearing the resolution, then the name builder, then the erase.
        var build = image.FindAll(Performance.Signatures.VariableNameBuild)[0];
        var insert = image.FindAll(Performance.Signatures.VarMapInsertOrGet)[0];
        var resolve = image.FindAll(Performance.Signatures.ScriptedValue)[0];
        Assert.Equal(build, get + 0x103 + 5 + *(int*)(get + 0x104));
        Assert.Equal(insert, get + 0x165 + 5 + *(int*)(get + 0x166));
        Assert.Equal(resolve + 0x38C + 5 + *(int*)(resolve + 0x38D), clear + 0x6D + 5 + *(int*)(clear + 0x6E));
        Assert.Equal(build, clear + 0xEA + 5 + *(int*)(clear + 0xEB));
        Assert.Equal(erase, clear + 0x110 + 5 + *(int*)(clear + 0x111));
    }
}
