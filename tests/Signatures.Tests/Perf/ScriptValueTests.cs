using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A scripted value on made-up data: the constant, the formula, the two tokens, and a variable whose name is built on
/// the stack and looked up in the thread's temporary map and in the scope's map; what goes to the game's own function;
/// the temporary map from the thread storage; and the fields as the installed game's own code shows them.
/// </summary>
[Collection("ScriptValues")] // with the micro-optimised evaluation: they share the scripted value's statics
public unsafe class ScriptValueTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private static readonly VariableName.Fields F = new(0x48, 0x30, 0x30, 0x3C, 0x358, 0x2C8, 0x2D4, 0x484, 0x340, 0x310);
    private const long Ger = 0x40000000 | 'G' | ('E' << 8) | ('R' << 16);

    private static int _formulaCalls, _entryCalls;
    private static nint _temporary;

    [UnmanagedCallersOnly] private static nint FormulaEvaluation(nint formula, nint output, nint scope) { _formulaCalls++; *(long*)output = 777; return output; }
    [UnmanagedCallersOnly] private static nint CountryOf(nint scopePlus8) => *(nint*)scopePlus8;
    [UnmanagedCallersOnly] private static nint FindMio(nint manager, uint token) => token == 5 ? manager + 0x100 : 0;
    [UnmanagedCallersOnly] private static nint FindSp(nint table, uint token) => token == 9 ? table + 0x100 : 0;
    [UnmanagedCallersOnly] private static nint TempVarMap() => _temporary;
    [UnmanagedCallersOnly] private static nint Resolve(nint value, nint scope, int* a, int* b, nint p1, nint p2, nint p3, nint p4, nint p5, nint p6)
    {
        // As the game's resolution: the two counts and what it finds of the scope are written through the pointers given.
        *a = 3; *b = 4; *(nint*)p1 = 1; *(nint*)p2 = 2; *(nint*)p3 = 3; *(nint*)p4 = 4; *(nint*)p5 = 5; *(nint*)p6 = 6;
        return scope != 0 ? *(nint*)scope : 0;
    }
    [UnmanagedCallersOnly] private static nint Entry(nint value, nint output, nint scope, nint index, byte fifth)
    {
        _entryCalls++;
        *(long*)output = *(byte*)(value + 9) != 0 ? *(long*)(value + 0x40) : 424242;
        return output;
    }

    /// <summary>Everything the evaluation asks, as test doubles: a scripted value, its prefix and index, a scope with a country.</summary>
    internal sealed class Doubles : IDisposable
    {
        private readonly nint _m = (nint)NativeMemory.AllocZeroed(0x4000);
        internal readonly nint Value, Prefix, Index, Default, Scope, Country, Manager, Table, Formula;
        private readonly List<nint> _allocated = [];

        internal Doubles()
        {
            Value = _m + 0x100;
            Prefix = _m + 0x200;
            Index = _m + 0x300;
            Default = _m + 0x1400;
            Scope = _m + 0x400;
            Country = _m + 0x500;
            Manager = _m + 0x600;
            Table = _m + 0x800;
            Formula = _m + 0x1000;
            *(nint*)(Scope + 8) = Country;
            *(nint*)(Country + 0xF68) = Manager;
            *(nint*)(Country + 0xFA8) = Manager;
            *(nint*)(Manager + 0x18) = Table;
            *(int*)(Manager + 0x100 + 0xC) = 7;
            *(int*)(Table + 0x100 + 0xC) = 9;
            ScriptValue.Entry = &Entry;
            ScriptValue.Formula = &FormulaEvaluation;
            ScriptValue.CountryOf = &CountryOf;
            ScriptValue.MioManager = 0xF68;
            ScriptValue.SpManager = 0xFA8;
            ScriptValue.SpTable = 0x18;
            ScriptValue.FindMio = &FindMio;
            ScriptValue.FindSp = &FindSp;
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
                _allocated.Add(block);
                bytes.CopyTo(new Span<byte>((void*)block, bytes.Length));
                *(nint*)at = block;
            }
            *(long*)(at + 0x10) = bytes.Length;
            *(long*)(at + 0x18) = bytes.Length <= 15 ? 15 : (long)bytes.Length;
        }

        /// <summary>
        /// The scripted value anew, named <paramref name="name"/> with its own index, prefix and default, evaluated under
        /// the scope, by the micro-optimised path with <paramref name="micro"/>; long.MinValue when the game's own
        /// function has to say.
        /// </summary>
        internal long Evaluate(string name, nint scope, nint index = 0, byte fifth = 0, bool temporaryOnly = false, nint prefix = 0,
            bool skipTemporary = false, byte flag = 0, nint fallback = 0, bool micro = false)
        {
            new Span<byte>((void*)Value, 0xC0).Clear();
            // No military industrial organisation and no special project: the tokens the game leaves unset.
            *(uint*)(Value + 0x34) = *(uint*)(Value + 0x38) = 0x4C17;
            Put(Value + 0x70, name);
            *(nint*)(Value + 0xA0) = index;
            *(nint*)(Value + 0x90) = prefix;
            *(nint*)(Value + 0x48) = fallback;
            *(byte*)(Value + 0xA) = flag;
            *(byte*)(Value + 0xE) = temporaryOnly ? (byte)1 : (byte)0;
            if (skipTemporary) *(int*)(Value + 0x64) = 1;
            long output = -1;
            var value = (byte*)Value;
            return micro ? ScriptValueMicro.TryEvaluate(value, (nint)(&output), scope, null, fifth) ? output : long.MinValue
                : ScriptValue.TryEvaluate(value, (nint)(&output), scope, null, fifth) ? output : long.MinValue;
        }

        public void Dispose()
        {
            NativeMemory.Free((void*)_m);
            foreach (var block in _allocated) NativeMemory.Free((void*)block);
            _temporary = 0;
        }
    }

    /// <summary>A variable map (its map at +0x10, its count at +0x20, its dynamic names at +0x30) with the given names.</summary>
    internal sealed class Variables : IDisposable
    {
        private readonly nint _m = (nint)NativeMemory.AllocZeroed(0x400);
        private readonly nint _buckets = (nint)NativeMemory.AllocZeroed((nuint)(0x30 * 16));
        private readonly List<nint> _heap = [];
        internal readonly nint Object;
        /// <summary>The table of the dynamic-names map's buckets (16 bytes each), once Dynamic built it.</summary>
        internal nint Buckets => _m + 0x180;

        internal Variables(params (string Name, long Value)[] entries)
        {
            Object = _m + 0x40;
            var map = Object + 0x10;
            *(nint*)(map + 8) = _buckets;
            *(int*)(map + 0x14) = 7;
            *(int*)(map + 0x10) = entries.Length;
            byte longest = 0;
            foreach (var (name, value) in entries)
            {
                var bytes = Encoding.ASCII.GetBytes(name);
                fixed (byte* at = bytes)
                {
                    var place = (int)(VarMap.Hash(at, bytes.Length) & 7);
                    var psl = 1;
                    while (*(byte*)(_buckets + place * 0x30 + 4) != 0) { place++; psl++; }
                    var bucket = _buckets + place * 0x30;
                    *(uint*)bucket = VarMap.Hash(at, bytes.Length);
                    *(byte*)(bucket + 4) = (byte)psl;
                    *(ulong*)(bucket + 0x18) = (ulong)bytes.Length;
                    if (bytes.Length > 15)
                    {
                        var block = (nint)NativeMemory.Alloc((nuint)bytes.Length);
                        _heap.Add(block);
                        bytes.CopyTo(new Span<byte>((void*)block, bytes.Length));
                        *(nint*)(bucket + 8) = block;
                        *(ulong*)(bucket + 0x20) = (ulong)bytes.Length;
                    }
                    else bytes.CopyTo(new Span<byte>((void*)(bucket + 8), bytes.Length));
                    *(long*)(bucket + 0x28) = value;
                    longest = (byte)Math.Max(psl, longest);
                }
            }
            *(byte*)(map + 0x18) = longest;
            *(byte*)(_buckets + (longest + 1 + 7) * 0x30 + 4) = 0xFF;
        }

        /// <summary>A dynamic-names map (an MSVC unordered_map of strings) holding the texts, at the map's +0x30: its first node in <paramref name="first"/>.</summary>
        internal void Dynamic(out nint first, params string[] texts)
        {
            var end = _m + 0x100;
            var buckets = _m + 0x180;
            var heap = _m + 0x200;
            first = heap;
            for (var b = 0; b < 8; b++) { *(nint*)(buckets + b * 16) = end; *(nint*)(buckets + b * 16 + 8) = end; }
            foreach (var text in texts)
            {
                var bytes = Encoding.ASCII.GetBytes(text);
                bytes.CopyTo(new Span<byte>((void*)(heap + 0x10), bytes.Length));
                *(long*)(heap + 0x20) = bytes.Length;
                *(long*)(heap + 0x18) = 15;
                uint hash = 0x811C9DC5;
                foreach (var c in text) hash = (hash ^ c) * 0x01000193;
                var bucket = buckets + (hash & 7) * 16;
                *(nint*)(heap + 8) = end;
                *(nint*)bucket = heap;
                *(nint*)(bucket + 8) = heap;
                heap += 0x40;
            }
            *(nint*)(_m + 0x08) = end;
            *(nint*)(_m + 0x18) = buckets;
            *(ulong*)(_m + 0x30) = 7;
            *(nint*)(Object + 0x30) = _m;
        }

        public void Dispose()
        {
            NativeMemory.Free((void*)_m);
            NativeMemory.Free((void*)_buckets);
            foreach (var block in _heap) NativeMemory.Free((void*)block);
        }
    }

    [Fact]
    public void AConstantAFormulaAndTheTwoTokensAreAnsweredWithoutTheGame()
    {
        using var d = new Doubles();
        long output = -1;
        byte* value = (byte*)d.Value;
        value[9] = 1;
        *(long*)(value + 0x40) = 42;
        Assert.True(ScriptValue.TryEvaluate(value, (nint)(&output), 0, null, 1));
        Assert.Equal(42L, output);

        // A formula: its base when it has no node, else its own evaluation.
        value[9] = 0;
        *(nint*)(value + 0xA8) = d.Formula;
        *(long*)(d.Formula + 0x18) = 5;
        Assert.True(ScriptValue.TryEvaluate(value, (nint)(&output), 0, null, 0));
        Assert.Equal(5L, output);
        *(int*)(d.Formula + 0x2C) = 3;
        Assert.True(ScriptValue.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
        Assert.Equal((777L, 1), (output, _formulaCalls));

        // A military industrial organisation: the country's manager's entry, its id with the flag; nothing found is the game's.
        *(nint*)(value + 0xA8) = 0;
        *(uint*)(value + 0x34) = 5;
        Assert.True(ScriptValue.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
        Assert.Equal(7L | 0x60000000, output);
        *(uint*)(value + 0x34) = 6;
        Assert.False(ScriptValue.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
        *(uint*)(value + 0x34) = 5;
        Assert.False(ScriptValue.TryEvaluate(value, (nint)(&output), 0, null, 0));        // no scope
        *(nint*)(d.Country + 0xF68) = 0;
        Assert.False(ScriptValue.TryEvaluate(value, (nint)(&output), d.Scope, null, 0)); // no manager
        *(nint*)(d.Country + 0xF68) = d.Manager;

        // A special project: the manager's table's entry, its id with the flag; none is 0; no table is the game's.
        *(uint*)(value + 0x34) = 0x4C17;
        *(uint*)(value + 0x38) = 9;
        Assert.True(ScriptValue.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
        Assert.Equal(9L | 0x10000000, output);
        *(uint*)(value + 0x38) = 8;
        Assert.True(ScriptValue.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
        Assert.Equal(0L, output);
        *(nint*)(d.Manager + 0x18) = 0;
        Assert.False(ScriptValue.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
        *(nint*)(d.Manager + 0x18) = d.Table;

        // The profiler's flag: the game's own function.
        *(uint*)(value + 0x38) = 0x4C17;
        value[11] = 1;
        Assert.False(ScriptValue.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
    }

    [Fact]
    public void AVariableIsLookedUpByItsBuiltNameInTheTemporaryMapThenTheScopes()
    {
        using var d = new Doubles();
        using var scopeMap = new Variables(("myvar", 11L), ("myvar^7", 12L), ("myvar^num", 13L), ("myvar@3_50000^7", 16L), ("averylongvariablename", 15L));
        using var temporary = new Variables(("myvar", 99L), ("temp", 98L));
        using var empty = new Variables();
        *(nint*)d.Scope = scopeMap.Object;

        // The temporary map first (empty here), then the scope's map by the built name.
        _temporary = empty.Object;
        Assert.Equal(11L, d.Evaluate("myvar", d.Scope));
        Assert.Equal(15L, d.Evaluate("averylongvariablename", d.Scope));
        Assert.Equal(0L, d.Evaluate("other", d.Scope));
        Assert.Equal(0L, d.Evaluate("other", 0));                                    // no scope: no map, 0

        // An index: the caret and its number, or "num".
        d.Put(d.Index + 0x70, "i");
        *(byte*)(d.Index + 9) = 1;
        *(long*)(d.Index + 0x40) = 700000;
        Assert.Equal(12L, d.Evaluate("myvar", d.Scope, d.Index));
        *(byte*)(d.Index + 0x98) = 1;
        Assert.Equal(13L, d.Evaluate("myvar", d.Scope, d.Index));
        *(byte*)(d.Index + 0x98) = 0;
        *(byte*)(d.Index + 9) = 0;                                                    // not a constant: asked through the entry (424242 / 100000)
        var before = _entryCalls;
        Assert.Equal((0L, before + 1), (d.Evaluate("myvar", d.Scope, d.Index), _entryCalls));

        // A prefix: a number with its fraction, right after the base's "@", as the names have them.
        d.Put(d.Prefix + 0x70, "p");
        *(byte*)(d.Prefix + 9) = 1;
        *(long*)(d.Prefix + 0x40) = 350000;
        *(byte*)(d.Index + 9) = 1;
        Assert.Equal(16L, d.Evaluate("myvar@", d.Scope, d.Index, prefix: d.Prefix));

        // Temporary only: the temporary map answers, else 0; no temporary map at all is the game's.
        _temporary = temporary.Object;
        Assert.Equal(99L, d.Evaluate("myvar", d.Scope, temporaryOnly: true));
        Assert.Equal(0L, d.Evaluate("other", d.Scope, temporaryOnly: true));
        _temporary = 0;
        Assert.Equal(long.MinValue, d.Evaluate("myvar", d.Scope, temporaryOnly: true));
        _temporary = empty.Object;
        Assert.Equal(0L, d.Evaluate("myvar", d.Scope, temporaryOnly: true));        // an empty one: nothing there
        // Not temporary only: the temporary map is still looked at first while the flag at +0x64 is clear.
        _temporary = temporary.Object;
        Assert.Equal(99L, d.Evaluate("myvar", d.Scope));
        Assert.Equal(11L, d.Evaluate("myvar", d.Scope, skipTemporary: true));

        // What goes to the game's own function.
        Assert.Equal(long.MinValue, d.Evaluate("myvar", d.Scope, fifth: 1));           // a fifth argument
        Assert.Equal(long.MinValue, d.Evaluate("myvar", d.Scope, flag: 1));            // the flag at +0xA
        Assert.Equal(long.MinValue, d.Evaluate("myvar", d.Scope, fallback: d.Prefix)); // a default
        Assert.Equal(long.MinValue, d.Evaluate(new string('a', 109), d.Scope));     // too long
        _temporary = empty.Object;
        Assert.Equal(long.MinValue, d.Evaluate("", d.Scope));
        // A dynamic variable is the game's: once the temporary map (kept empty here) has had its look first.
        scopeMap.Dynamic(out _, "myvar");
        Assert.Equal(long.MinValue, d.Evaluate("myvar", d.Scope));                  // a dynamic variable
        scopeMap.Dynamic(out _, "else");
        Assert.Equal(11L, d.Evaluate("myvar", d.Scope));
    }

    [Fact]
    public void TheTemporaryMapIsTheThreadStoragesWhenItsFlagIsSetElseTheGames()
    {
        var storage = (nint)NativeMemory.AllocZeroed((nuint)0x2200);
        try
        {
            ScriptValue.TempVarMap = &TempVarMap;
            _temporary = 0x1234;
            Assert.Equal(0x1234, ScriptValue.Temporary(storage));
            *(byte*)(storage + 0x20E8) = 1;
            Assert.Equal(storage + 0x30, ScriptValue.Temporary(storage));
            Assert.Equal(0x1234, ScriptValue.Temporary(0));
        }
        finally { NativeMemory.Free((void*)storage); _temporary = 0; }
    }

    [Fact]
    public void TheFieldsAreTheOnesTheGamesOwnCodeUses()
    {
        var image = Game.Value;
        nint Find(string pattern) => image.FindAll(pattern)[0];
        var at = Find(Performance.Signatures.ScriptedValue);
        ScriptValue.Read(at);
        Assert.Equal(Find(Performance.Signatures.FormulaEvaluation), (nint)ScriptValue.Formula);
        Assert.Equal((0xF68, 0xFA8, 0x18), (ScriptValue.MioManager, ScriptValue.SpManager, ScriptValue.SpTable));
        Assert.True(ScriptValue.TlsIndex != 0 && image.InData(ScriptValue.TlsIndex, 4), "the thread storage's slot is not in the game's data");
        Assert.Equal(JitLayout.Resolve(image).TlsIndex, ScriptValue.TlsIndex);
        // The temporary map's getter reads the same slot, and the resolution is what the game's evaluation calls after the name.
        Assert.Equal(ScriptValue.TlsIndex, (nint)ScriptValue.TempVarMap + 0xF + 6 + *(int*)((nint)ScriptValue.TempVarMap + 0x11));
        Assert.Equal(0x58B040, (nint)ScriptValue.Resolve - image.Base);
    }
}
