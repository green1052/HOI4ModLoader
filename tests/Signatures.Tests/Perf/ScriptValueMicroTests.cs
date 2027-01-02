using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The micro-optimised evaluation of a scripted variable on made-up data: a constant default, a fifth argument's
/// special token, a name's hash remembered and continued, a dynamic-names map remembered as not holding a name, the
/// maps' bits and the world's change; and the game's own code as the installation reads it.
/// </summary>
[Collection("ScriptValues")] // with the scripted values' evaluation: they share its statics
public unsafe class ScriptValueMicroTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private static nint _temporary;
    private static int _tokenAsks;

    [UnmanagedCallersOnly] private static nint TempVarMap() => _temporary;
    [UnmanagedCallersOnly] private static nint Resolve(nint value, nint scope, int* a, int* b, nint p1, nint p2, nint p3, nint p4, nint p5, nint p6) => scope != 0 ? *(nint*)scope : 0;
    [UnmanagedCallersOnly] private static nint SpecialToken(byte* value, nint scope) { _tokenAsks++; return scope != 0 ? (nint)value : 0; }
    [UnmanagedCallersOnly] private static nint Convert(nint output, nint token) { *(long*)output = 500000; return output; }
    [UnmanagedCallersOnly] private static nint Entry(nint value, nint output, nint scope, nint index, byte fifth) { *(long*)output = 424242; return output; }

    /// <summary>The path over a scripted value's doubles, a scope's map, a thread's temporary map and the slot of the world.</summary>
    private sealed class World : IDisposable
    {
        internal readonly ScriptValueTests.Doubles D = new();
        internal readonly ScriptValueTests.Variables Scope = new(("myvar", 11L), ("myvar^7", 12L), ("myvar@3_50000^7", 16L), (new string('x', 100), 17L));
        internal readonly ScriptValueTests.Variables Temporary = new(("myvar", 99L));
        internal readonly ScriptValueTests.Variables Empty = new();
        private readonly nint _block = (nint)NativeMemory.AllocZeroed((nuint)0x20);
        /// <summary>The slot of the game state: which world is loaded.</summary>
        internal nint Slot => _block;
        /// <summary>The trigger log's flag.</summary>
        internal byte* Log => (byte*)_block + 8;

        internal World()
        {
            *(nint*)D.Scope = Scope.Object;
            _temporary = Empty.Object;
            ScriptValue.TempVarMap = &TempVarMap;
            ScriptValue.Resolve = &Resolve;
            ScriptValueMicro.SpecialToken = &SpecialToken;
            ScriptValueMicro.Convert = &Convert;
            ScriptValueMicro.TriggerLog = (nint)Log;
            ScriptValueMicro.GameStateSlot = Slot;
            ScriptValueMicro.Prepare();
        }

        /// <summary>A constant scripted value, the default of the value under test.</summary>
        internal void Constant(nint value, long number)
        {
            D.Put(value + 0x70, "d");
            *(byte*)(value + 9) = 1;
            *(long*)(value + 0x40) = number;
        }

        public void Dispose()
        {
            D.Dispose();
            Scope.Dispose();
            Temporary.Dispose();
            Empty.Dispose();
            NativeMemory.Free((void*)_block);
            _temporary = 0;
        }
    }

    [Fact]
    public void AConstantDefaultAndASpecialTokenAreAnsweredWhereThePlainPathGivesUp()
    {
        using var w = new World();
        var d = w.D;
        w.Constant(d.Default, 5);
        // A constant default: the variable when it is there, the default when it is not; the plain path says the game's.
        Assert.Equal(11L, d.Evaluate("myvar", d.Scope, fallback: d.Default, micro: true));
        Assert.Equal(5L, d.Evaluate("other", d.Scope, fallback: d.Default, micro: true));
        d.Evaluate("other", d.Scope, fallback: d.Default, micro: true);
        long output = -1;
        Assert.False(ScriptValue.Variable((byte*)d.Value, (nint)(&output), d.Scope, null, 0)); // the plain path: a default is the game's
        Assert.Equal(5L, d.Evaluate("myvar", 0, fallback: d.Default, micro: true));             // no scope: no map, the default

        // A default that is not a constant, or a temporary-only value with a default: the plain path.
        *(byte*)(d.Default + 9) = 0;
        Assert.Equal(long.MinValue, d.Evaluate("other", d.Scope, fallback: d.Default, micro: true));
        *(byte*)(d.Default + 9) = 1;
        Assert.Equal(long.MinValue, d.Evaluate("other", d.Scope, temporaryOnly: true, fallback: d.Default, micro: true));

        // A fifth argument: the special token, converted, before the scope's map; without one, the default.
        _tokenAsks = 0;
        Assert.Equal((500000L, 1), (d.Evaluate("myvar", d.Scope, fifth: 1, fallback: d.Default, micro: true), _tokenAsks));
        Assert.Equal(5L, d.Evaluate("other", 0, fifth: 1, fallback: d.Default, micro: true));   // no scope: no token

        // A formula, a token, the flag at +0xA or the one at +0xB set: the plain path, each of them.
        d.Evaluate("myvar", d.Scope, micro: true);
        var value = (byte*)d.Value;
        *(nint*)(value + 0xA8) = 1;
        Assert.False(ScriptValueMicro.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
        *(nint*)(value + 0xA8) = 0;
        *(uint*)(value + 0x34) = 5;
        Assert.False(ScriptValueMicro.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
        *(uint*)(value + 0x34) = 0x4C17;
        value[0xA] = 1;
        Assert.False(ScriptValueMicro.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));
        value[0xA] = 0;
        value[0xB] = 1;
        Assert.False(ScriptValueMicro.TryEvaluate(value, (nint)(&output), d.Scope, null, 0));

        // The trigger log on: the plain path.
        *w.Log = 1;
        Assert.Equal(long.MinValue, d.Evaluate("myvar", d.Scope, fallback: d.Default, micro: true));
        *w.Log = 0;

        // A base of 191 bytes or more: the plain path; one of 190 is answered.
        using var longMaps = new ScriptValueTests.Variables((new string('y', 190), 18L), (new string('y', 191), 19L));
        *(nint*)d.Scope = longMaps.Object;
        Assert.Equal(18L, d.Evaluate(new string('y', 190), d.Scope, micro: true));
        Assert.Equal(long.MinValue, d.Evaluate(new string('y', 191), d.Scope, micro: true));
    }

    [Fact]
    public void ANameIsHashedFromWhatIsRememberedAndContinuedOverItsParts()
    {
        using var w = new World();
        var d = w.D;
        // The base's hash continued over what was added is the whole name's hash.
        fixed (byte* whole = "myvar@3_50000^7"u8)
        {
            var hash = VarMap.Hash(whole, 5);
            Assert.Equal(VarMap.Hash(whole, 15), ScriptValueMicro.Continue(hash, whole + 5, 10));
            Assert.Equal(hash, ScriptValueMicro.Continue(hash, whole + 5, 0));
        }
        // The base alone: found at once, and remembered (the place carries the world's tag).
        Assert.Equal(0, ScriptValueMicro.PlaceState((byte*)d.Value));
        Assert.Equal(11L, d.Evaluate("myvar", d.Scope, micro: true));
        Assert.True(ScriptValueMicro.PlaceState((byte*)d.Value) >= 2);
        // With an index: the same base, the name built on the stack.
        d.Put(d.Index + 0x70, "i");
        *(byte*)(d.Index + 9) = 1;
        *(long*)(d.Index + 0x40) = 700000;
        Assert.Equal(12L, d.Evaluate("myvar", d.Scope, d.Index, micro: true));
        // With a prefix and an index.
        d.Put(d.Prefix + 0x70, "p");
        *(byte*)(d.Prefix + 9) = 1;
        *(long*)(d.Prefix + 0x40) = 350000;
        Assert.Equal(16L, d.Evaluate("myvar@", d.Scope, d.Index, prefix: d.Prefix, micro: true));
        // A base longer than 96 bytes is never remembered, and still found.
        Assert.Equal(17L, d.Evaluate(new string('x', 100), d.Scope, micro: true));
        // A prefix that is none of the three kinds, or an index that does not fit after a long base: the plain path.
        *(long*)(d.Prefix + 0x40) = -1;
        Assert.Equal(long.MinValue, d.Evaluate("myvar@", d.Scope, 0, prefix: d.Prefix, micro: true));
        Assert.Equal(long.MinValue, d.Evaluate(new string('y', 224), d.Scope, d.Index, micro: true));
    }

    [Fact]
    public void ADynamicNamesMapIsRememberedAsNotHoldingTheNameUntilAnotherWorldIsLoaded()
    {
        using var w = new World();
        var d = w.D;
        w.Scope.Dynamic(out var node, "else");
        // The dynamic names are searched, and the map remembered as not holding the base: the variable answers.
        Assert.Equal(11L, d.Evaluate("myvar", d.Scope, micro: true));
        Assert.Equal(0, ScriptValueMicro.DynamicBit(*(nint*)(w.Scope.Object + 0x30)));
        // The same map with the base in it now, in its bucket, its buckets and size as they were: not searched again.
        var dynamic = *(nint*)(w.Scope.Object + 0x30);
        fixed (byte* myvar = "myvar"u8)
        {
            var bucket = w.Scope.Buckets + (long)(VarMap.Hash(myvar, 5) & 7) * 16;
            Encoding.ASCII.GetBytes("myvar").CopyTo(new Span<byte>((void*)(node + 0x10), 5));
            *(long*)(node + 0x20) = 5;
            *(nint*)bucket = node;
            *(nint*)(bucket + 8) = node;
            Assert.NotEqual(0, VariableName.Find(dynamic, new ReadOnlySpan<byte>(myvar, 5)));
        }
        Assert.Equal(11L, d.Evaluate("myvar", d.Scope, micro: true));
        // Another world: nothing is remembered, and the dynamic variable is the plain path's.
        *(nint*)w.Slot = 1;
        ScriptValueMicro.Poll();
        Assert.Equal(long.MinValue, d.Evaluate("myvar", d.Scope, micro: true));

        // The base in the dynamic names from the start: the plain path, nothing remembered of it.
        using var other = new World();
        other.Scope.Dynamic(out _, "myvar");
        Assert.Equal(long.MinValue, other.D.Evaluate("myvar", other.D.Scope, micro: true));
        Assert.Equal(0L, other.D.Evaluate("other", other.D.Scope, micro: true));
        Assert.Equal(0, ScriptValueMicro.DynamicBit(*(nint*)(other.Scope.Object + 0x30)));
    }

    [Fact]
    public void MapsAreGivenBitsUpToEightAndForgottenWithTheWorld()
    {
        ScriptValueMicro.Prepare();
        var maps = (nint)NativeMemory.AllocZeroed((nuint)(9 * 0x40));
        try
        {
            for (var i = 0; i < 9; i++) { *(nint*)(maps + i * 0x40 + 0x18) = i + 1; *(long*)(maps + i * 0x40 + 0x10) = 1; }
            for (var i = 0; i < 8; i++) Assert.Equal(i, ScriptValueMicro.DynamicBit(maps + i * 0x40));
            Assert.Equal(-1, ScriptValueMicro.DynamicBit(maps + 8 * 0x40));
            // The same address with other buckets, or another size: none; as it was: its bit.
            *(nint*)(maps + 0x18) = 99;
            Assert.Equal(-1, ScriptValueMicro.DynamicBit(maps));
            *(nint*)(maps + 0x18) = 1;
            *(long*)(maps + 0x10) = 2;
            Assert.Equal(-1, ScriptValueMicro.DynamicBit(maps));
            *(long*)(maps + 0x10) = 1;
            Assert.Equal(0, ScriptValueMicro.DynamicBit(maps));
            // Another world: the maps are forgotten, and the first one asked for has the first bit.
            var slot = (nint)NativeMemory.AllocZeroed(8);
            try
            {
                ScriptValueMicro.GameStateSlot = slot;
                *(nint*)slot = 7;
                ScriptValueMicro.Poll();
                Assert.Equal(0, ScriptValueMicro.DynamicBit(maps + 0x40));
            }
            finally { NativeMemory.Free((void*)slot); }
        }
        finally { NativeMemory.Free((void*)maps); }
    }

    [Fact]
    public void TheGamesOwnCodeShowsTheSpecialTokenItsConversionAndTheLogFlag()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.ScriptedValue)[0];
        var game = JitLayout.Resolve(image);
        ScriptValueMicro.Read(at, game.TriggerLogFlag);
        Assert.Equal(image.Base + 0x58C010, (nint)ScriptValueMicro.SpecialToken);
        Assert.Equal(image.Base + 0x58C970, (nint)ScriptValueMicro.Convert);
        // The flag is the one the triggers' evaluation (the game's TriggerIsValid) compares before its log.
        var evaluation = (byte*)game.Evaluation;
        Assert.Equal(game.TriggerLogFlag, game.Evaluation + 0x68 + 7 + *(int*)(evaluation + 0x6A));
    }
}
