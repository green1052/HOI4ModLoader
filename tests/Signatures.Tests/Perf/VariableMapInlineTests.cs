using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The scope's variable map found without the game's resolution, on made-up data: the global map, a state's, a
/// country's through the tag table, the scope's own state, the chain's tokens; what goes to the game; and the tokens
/// as the installed game's walk of a scope compares them.
/// </summary>
[Collection("ScriptValues")] // with the scripted values' evaluation: it shares its statics
public unsafe class VariableMapInlineTests
{
    private const nint VanillaMap = 0x7777;
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private static int _vanilla;

    [UnmanagedCallersOnly] private static nint Resolve(nint value, nint scope, int* a, int* b, nint p1, nint p2, nint p3, nint p4, nint p5, nint p6) { _vanilla++; return VanillaMap; }

    /// <summary>A game state with its tables, a value, and scopes linked as the game links them.</summary>
    private sealed class World : IDisposable
    {
        private readonly nint _m = (nint)NativeMemory.AllocZeroed((nuint)0x8000);
        internal readonly nint State, Slot, Value, Scope, Other, Third;
        private const nint GlobalMap = 0x1111, SecondStateMap = 0x5555, CountryMap = 0x3333;

        internal World()
        {
            Slot = _m + 0x10;
            State = _m + 0x1000;
            Value = _m + 0x3000;
            Scope = _m + 0x3400;
            Other = _m + 0x3800;
            Third = _m + 0x3C00;
            var states = _m + 0x4000;
            var tags = _m + 0x5000;
            var countries = _m + 0x6000;
            *(nint*)Slot = State;
            *(nint*)(State + 0x980) = GlobalMap;
            *(nint*)(State + 0x2C8) = states;
            *(int*)(State + 0x2D4) = 4;                                  // four states: none, the second with a map, the third without, none
            *(nint*)(states + 2 * 8) = _m + 0x7000;
            *(nint*)(_m + 0x7000 + 0x7F8) = SecondStateMap;
            *(nint*)(states + 3 * 8) = _m + 0x7400;                              // a state without a map
            *(nint*)(State + 0x340) = tags;
            *(nint*)(State + 0x310) = countries;
            *(int*)(tags + 7 * 4) = 3;
            *(nint*)(countries + 3 * 8) = _m + 0x7200;
            *(nint*)(_m + 0x7200 + 0x218) = CountryMap;
            *(int*)(tags + 9 * 4) = 5;                                   // a tag whose country is not there
            *(nint*)(countries + 5 * 8) = 0;
            // The scope: a country's (tag 7, resolved above) or the second state's.
            *(int*)(Scope + 8) = 7;
            *(int*)(Scope + 0xA8) = 2;
            *(int*)(Other + 8) = 7;
            VariableMapInline.GameStateSlot = Slot;
            VariableMapInline.TagToIndex = 0x340;
            VariableMapInline.Countries = 0x310;
            VariableMapInline.Token20 = 0x298F;
            VariableMapInline.Token18 = 0x2C94;
            VariableMapInline.Token28 = 0x2C95;
            VariableMapInline.Ready = true;
            ScriptValue.Resolve = &Resolve;
        }

        /// <summary>The value with its chain of <paramref name="tokens"/> and its expected state.</summary>
        internal void ValueWith(int expectedState = 0, params uint[] tokens)
        {
            new Span<byte>((void*)Value, 0xC0).Clear();
            *(int*)(Value + 0x28) = expectedState;
            fixed (uint* t = tokens) { *(nint*)(Value + 0x58) = (nint)t; *(int*)(Value + 0x64) = tokens.Length; }
        }

        /// <summary>The map for the scope; how often the game's resolution was asked is in <see cref="_vanilla"/>.</summary>
        internal nint Map(nint scope) { _vanilla = 0; return VariableMapInline.Resolve((byte*)Value, scope); }

        public void Dispose()
        {
            NativeMemory.Free((void*)_m);
            VariableMapInline.Ready = false;
        }
    }

    [Fact]
    public void TheMapsGlobalStateCountryAndChainAreReadFromTheValuesFields()
    {
        using var w = new World();
        // The scope's own tag names a country, whose map is read through the tag table; without a tag, its state's.
        w.ValueWith();
        Assert.Equal((0x3333, 0), (w.Map(w.Scope), _vanilla));
        *(int*)(w.Scope + 8) = 0;
        Assert.Equal((0x5555, 0), (w.Map(w.Scope), _vanilla));
        *(int*)(w.Scope + 0xA8) = 3;
        Assert.Equal((0L, 0), (w.Map(w.Scope), _vanilla));                     // a state that is there, without a map: none
        *(int*)(w.Scope + 0xA8) = 1;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));           // a state that is not there
        *(int*)(w.Scope + 0xA8) = 4;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));           // beyond the count
        *(int*)(w.Scope + 0xA8) = 0;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));           // neither a tag nor a state
        *(int*)(w.Scope + 0xA8) = 2;
        *(int*)(w.Scope + 8) = 9;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));           // a tag without a country
        *(int*)(w.Scope + 8) = 7;

        // The game's own map; a state by the value's expected number.
        *(byte*)(w.Value + 0x0C) = 1;
        Assert.Equal((0x1111, 0), (w.Map(w.Scope), _vanilla));
        *(byte*)(w.Value + 0x0C) = 0;
        w.ValueWith(expectedState: 1);
        Assert.Equal(VanillaMap, w.Map(w.Scope));                            // the first state is not there
        Assert.Equal(1, _vanilla);
        w.ValueWith(expectedState: 2);
        Assert.Equal((0x5555, 0), (w.Map(w.Scope), _vanilla));
        w.ValueWith(expectedState: 3);
        Assert.Equal((0L, 0), (w.Map(w.Scope), _vanilla));                   // a state that is there, without a map: none
        w.ValueWith(expectedState: 4);
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));

        // The chain: each token steps to another scope; an unknown one leaves the scope; a missing scope is the game's.
        w.ValueWith(0, 0x298Fu);
        *(nint*)(w.Scope + 0x20) = w.Other;
        Assert.Equal((0x3333, 0), (w.Map(w.Scope), _vanilla));             // through +0x20 to the other scope's country
        *(int*)(w.Scope + 0xA8) = 0;
        *(int*)(w.Scope + 8) = 0;
        Assert.Equal((0x3333, 0), (w.Map(w.Scope), _vanilla));             // the scope itself has neither
        w.ValueWith(0, 0x2C94u);
        *(nint*)(w.Scope + 0x18) = w.Other;
        Assert.Equal((0x3333, 0), (w.Map(w.Scope), _vanilla));
        w.ValueWith(0, 0x2C95u, 0x298Fu);
        *(nint*)(w.Scope + 0x28) = w.Third;
        *(nint*)(w.Third + 0x20) = w.Other;
        Assert.Equal((0x3333, 0), (w.Map(w.Scope), _vanilla));
        w.ValueWith(0, 0x298Fu, 77u);                                       // an unknown token leaves the scope as it is
        Assert.Equal((0x3333, 0), (w.Map(w.Scope), _vanilla));
        w.ValueWith(0, 0x298Fu);
        *(nint*)(w.Scope + 0x20) = 0;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));           // the chain leads nowhere
        Assert.Equal((VanillaMap, 1), (w.Map(0), _vanilla));                 // no scope at all

        // What else the value may carry: the game's.
        *(int*)(w.Scope + 8) = 7;
        w.ValueWith();
        Assert.Equal((0x3333, 0), (w.Map(w.Scope), _vanilla));
        *(int*)(w.Value + 0x18) = 1;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));
        *(int*)(w.Value + 0x18) = 0;
        *(long*)(w.Value + 0x20) = 1;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));
        *(long*)(w.Value + 0x20) = 0;
        *(int*)(w.Value + 0x2C) = 1;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));
        *(int*)(w.Value + 0x2C) = 0;
        *(int*)(w.Value + 0x30) = 1;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));
        *(int*)(w.Value + 0x30) = 0;
        *(long*)(w.Value + 0x50) = 1;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));
        *(long*)(w.Value + 0x50) = 0;
        *(int*)(w.Value + 0x10) = 1;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));
        *(int*)(w.Value + 0x10) = 0;
        *(int*)(w.Value + 0x64) = 2;
        *(nint*)(w.Value + 0x58) = 0;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));           // a count without the chain
        *(int*)(w.Value + 0x64) = 0;
        Assert.Equal((0x3333, 0), (w.Map(w.Scope), _vanilla));

        // Without the game state, or without its tables: the game's.
        *(nint*)w.Slot = 0;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));
        *(nint*)w.Slot = w.State;
        VariableMapInline.TagToIndex = 0;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));
        VariableMapInline.TagToIndex = 0x340;
        *(nint*)(w.State + 0x340) = 0;
        Assert.Equal((VanillaMap, 1), (w.Map(w.Scope), _vanilla));
    }

    [Fact]
    public void TheTokensAreTheOnesTheGamesWalkCompares()
    {
        var image = Game.Value;
        var evaluate = image.FindAll(Performance.Signatures.ScriptedValue)[0];
        var resolve = evaluate + 0x38C + 5 + *(int*)(evaluate + 0x38D);
        Assert.Equal(image.Base + 0x58B040, resolve);
        VariableMapInline.Read(resolve, JitLayout.Resolve(image));
        Assert.Equal((0x298Fu, 0x2C94u, 0x2C95u), (VariableMapInline.Token20, VariableMapInline.Token18, VariableMapInline.Token28));
        Assert.Equal(image.Base + 0x58CCE0, resolve + 0x8D8 + 12 + *(int*)(resolve + 0x8D8 + 8));
        Assert.Equal((0x340, 0x310), (VariableMapInline.TagToIndex, VariableMapInline.Countries));
        VariableMapInline.Ready = false;
    }
}
