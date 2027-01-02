using HOI4ModLoader;

namespace Performance;

/// <summary>
/// The scope's variable map of a scripted value, found without the game's resolution: the value's own fields say
/// which map it is: the game's global one, a state's by its number, or the scope's, after the scope has been walked
/// along the value's chain of link tokens (three tokens, each to another field of a scope), as a country's through the
/// game state's tag table or as a state's by the scope's number. Anything else (a value that names a country by text,
/// a kind that is not 0, other fields set, a scope missing on the way, a state out of range) goes to the game's
/// own resolution.
/// </summary>
internal static unsafe class VariableMapInline
{
    // A scripted value: whether it is the game's own (+0x0C), its kind (+0x10), the fixed name (+0x18: its length and its
    // buffer, empty when both are 0), the expected state (+0x28), the fields that must be clear (+0x2C, +0x30, +0x50), the
    // chain (+0x58, its count +0x64). A scope: the tag (+8) and the state (+0xA8), and where the three tokens lead (+0x20,
    // +0x18, +0x28). The game state: the global map (+0x980), the states (+0x2C8, their count +0x2D4). A state's map (+0x7F8),
    // a country's (+0x218).
    private const int Global = 0x0C, Kind = 0x10, FixedLength = 0x18, FixedBuffer = 0x20, ExpectedState = 0x28, Clear1 = 0x2C, Clear2 = 0x30, Clear3 = 0x50,
        Chain = 0x58, ChainCount = 0x64, TagOfScope = 0x08, StateOfScope = 0xA8, StateMap = 0x7F8, CountryMap = 0x218,
        GameGlobal = 0x980, GameStates = 0x2C8, GameStateCount = 0x2D4;
    private const int WalkCall = 0x8D8;

    internal static volatile bool Ready;
    /// <summary>The three link tokens of a chain, each read from the game's walk of a scope: lead to +0x20, to +0x18 and to +0x28 of a scope.</summary>
    internal static uint Token20, Token18, Token28;
    internal static nint GameStateSlot, TagToIndex, Countries;

    internal static void Install(Logger log) => Part.Try(log, "the variable map found without the game's resolution", () =>
    {
        var game = TriggerJit.Game ?? JitLayout.Resolve();
        var evaluate = Sig.Find(Signatures.ScriptedValue);
        var at = Callee(evaluate, 0x38C);
        // The game's resolution stays the way back; the game state's slot and its two tables are the triggers'.
        ScriptValue.Resolve = (delegate* unmanaged<nint, nint, int*, int*, nint, nint, nint, nint, nint, nint, nint>)at;
        Read(at, game);
    });

    /// <summary>
    /// The three link tokens from the game's resolution of a scope's variable map, each from the walk of the scope's
    /// chain that it calls: the first compared, the two after it by their distances. Throws when the game's code is
    /// not shaped that way.
    /// </summary>
    internal static void Read(nint at, JitLayout game)
    {
        // The resolution walks the scope's chain through one function: its tokens are compared as constants there.
        if (*(byte*)(at + WalkCall) != 0x49 || *(byte*)(at + WalkCall + 1) != 0x8D || *(byte*)(at + WalkCall + 2) != 0x57 || *(byte*)(at + WalkCall + 3) != 0x58 ||
            *(byte*)(at + WalkCall + 4) != 0x49 || *(byte*)(at + WalkCall + 5) != 0x8B || *(byte*)(at + WalkCall + 6) != 0xCE || *(byte*)(at + WalkCall + 7) != 0xE8)
            throw new InvalidOperationException("the game's resolution does not walk its chain where it did");
        var walk = (byte*)Callee(at, WalkCall + 7);
        static void Expect(byte* at, int offset, params byte[] opcode)
        {
            for (var i = 0; i < opcode.Length; i++)
                if (at[offset + i] != opcode[i]) throw new InvalidOperationException($"the game's walk of a scope at +{offset:X} is not {Convert.ToHexString(opcode)}");
        }
        Expect(walk, 0x13, 0x81, 0xEA);
        Expect(walk, 0x1B, 0x81, 0xEA);
        Expect(walk, 0x23, 0x83, 0xFA);
        Expect(walk, 0x28, 0x48, 0x8B, 0x49, 0x28);
        Expect(walk, 0x2E, 0x48, 0x8B, 0x49, 0x18);
        Expect(walk, 0x34, 0x48, 0x8B, 0x49, 0x20);
        Token20 = *(uint*)(walk + 0x15);
        Token18 = Token20 + (uint)*(int*)(walk + 0x1D);
        Token28 = Token18 + walk[0x25];
        GameStateSlot = game.GameState;
        TagToIndex = game.TagToIndex;
        Countries = game.Countries;
        Ready = true;
    }

    private static nint Callee(nint at, int offset) => *(byte*)(at + offset) == 0xE8 ? at + offset + 5 + *(int*)(at + offset + 1) : 0;

    /// <summary>
    /// The scope's variable map of the value, the fast way when the value allows it, else through the game's own
    /// resolution (with room for what it finds of the scope). The two counts the resolution fills are not filled on
    /// the fast way: nothing reads them.
    /// </summary>
    internal static nint Resolve(byte* value, nint scope)
    {
        var state = GameStateSlot != 0 ? *(nint*)GameStateSlot : 0;
        if (state != 0)
        {
            if (*(int*)(value + Global) != 0) return *(nint*)(state + GameGlobal);
            if (*(int*)(value + FixedLength) <= 0 && *(long*)(value + FixedBuffer) == 0)
            {
                var expected = *(int*)(value + ExpectedState);
                if (expected > 0) return State(state, expected, out var map) ? map : Vanilla(value, scope);
                if (*(int*)(value + Clear1) == 0 && *(int*)(value + Clear2) == 0 && *(long*)(value + Clear3) == 0 && *(int*)(value + Kind) == 0 && scope != 0)
                {
                    var target = scope;
                    var count = *(int*)(value + ChainCount);
                    if (count > 0)
                    {
                        var chain = *(uint**)(value + Chain);
                        if (chain == null) return Vanilla(value, scope);
                        for (var i = 0; i < count; i++)
                        {
                            // An unknown token leaves the scope as it is.
                            var token = chain[i];
                            if (token == Token20) target = *(nint*)(target + 0x20);
                            else if (token == Token18) target = *(nint*)(target + 0x18);
                            else if (token == Token28) target = *(nint*)(target + 0x28);
                            if (target == 0) return Vanilla(value, scope);
                        }
                    }
                    var tag = *(int*)(target + TagOfScope);
                    if (tag > 0)
                    {
                        if (TagToIndex != 0 && Countries != 0)
                        {
                            var indices = *(nint*)(state + TagToIndex);
                            var countries = *(nint*)(state + Countries);
                            if (indices != 0 && countries != 0)
                            {
                                var country = *(nint*)(countries + (long)*(int*)(indices + tag * 4L) * 8);
                                if (country != 0) return *(nint*)(country + CountryMap);
                            }
                        }
                        return Vanilla(value, scope);
                    }
                    var id = *(int*)(target + StateOfScope);
                    if (id > 0 && State(state, id, out var stateMap)) return stateMap;
                }
            }
        }
        return Vanilla(value, scope);
    }

    /// <summary>The map of the state number <paramref name="id"/>: false when there is no such state.</summary>
    private static bool State(nint state, int id, out nint map)
    {
        map = 0;
        if (id >= *(int*)(state + GameStateCount)) return false;
        var found = *(nint*)(*(nint*)(state + GameStates) + (long)id * 8);
        if (found == 0) return false;
        map = *(nint*)(found + StateMap);
        return true;
    }

    private static nint Vanilla(byte* value, nint scope) => ScriptValue.ResolveVanilla(value, scope);
}
