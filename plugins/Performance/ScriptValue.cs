using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A scripted value's evaluation. A constant is its number; a formula with no nodes is its base, else the formula's own
/// evaluation (through its entry, so the formula JIT's when that is on); a military industrial organisation or a special
/// project token is found through the scope's country without the game's error paths; a variable's name is built on the
/// stack and looked up in the thread's temporary map and in the scope's variable map by one probe each. Whatever is
/// none of these (a dynamic variable, a default that is not a constant, the profiler or the trigger log on, a name too
/// long) goes to the game's own function.
/// </summary>
internal sealed unsafe class ScriptValue
{
    [Function(CallingConventions.Microsoft)] internal delegate nint EvaluateFn(nint value, nint output, nint scope, nint index, byte fifth);

    // A scripted value: whether it is a constant (+9), the "num" index (+0x98), its number (+0x40), its default (+0x48), its
    // name (+0x70, its length +0x80, its capacity +0x88), its prefix (+0x90) and its index (+0xA0), the flag at +0xA and
    // the "temporary only" at +0xE; a formula: its base (+0x18) and its node count (+0x2C). A variable map: its map at
    // +0x10 (its count at +0x20) and its dynamic names at +0x30.
    private const int Constant = 9, IsNum = 0x98, NumberAt = 0x40, Default = 0x48, FormulaAt = 0xA8, Base = 0x18, Nodes = 0x2C,
        MioToken = 0x34, SpToken = 0x38, Name = 0x70, NameLength = 0x80, NameCapacity = 0x88, Prefix = 0x90, Index = 0xA0;
    private const uint NoToken = 0x4C17, MioFlag = 0x60000000, SpFlag = 0x10000000;
    private const int LongestBase = 108, NameRoom = 160, IndexRoom = 24, MapAt = 0x10, Dynamic = 0x30, BucketValue = 0x28, TemporaryFlag = 0x20E8;

    /// <summary>The evaluation's own entry: what a prefix or an index that is not a constant is asked through (hooked, so back here).</summary>
    internal static delegate* unmanaged<nint, nint, nint, nint, byte, nint> Entry;
    /// <summary>CScriptedValueFormula::Evaluate(formula, out, scope) -> out, as its entry has it.</summary>
    internal static delegate* unmanaged<nint, nint, nint, nint> Formula;
    /// <summary>The scope's country: asked of the scope's +8.</summary>
    internal static delegate* unmanaged<nint, nint> CountryOf;
    /// <summary>A manager's entry with a token: the military industrial organisations' and the special projects'.</summary>
    internal static delegate* unmanaged<nint, uint, nint> FindMio, FindSp;
    /// <summary>In a country: the two managers; in the projects' manager: its table.</summary>
    internal static int MioManager, SpManager, SpTable;
    /// <summary>The thread's temporary variable map, asked of the game when the thread storage has none.</summary>
    internal static delegate* unmanaged<nint> TempVarMap;
    /// <summary>The slot with the index of the game's thread storage.</summary>
    internal static nint TlsIndex;
    /// <summary>The scope's variable map for a value (out: two ints and six words the game's code fills beside it).</summary>
    internal static delegate* unmanaged<nint, nint, int*, int*, nint, nint, nint, nint, nint, nint, nint> Resolve;

    private IHook<EvaluateFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the scripted values' evaluation", () =>
    {
        var game = TriggerJit.Game ?? JitLayout.Resolve();
        var at = Sig.Find(Signatures.ScriptedValue);
        Read(at);
        // The variable's prefix is formatted as the names are: the same fields and slots.
        VariableName.Layout = VariableName.Read(Sig.Find(Signatures.VariableNameBuild), at, Sig.Find(Signatures.OperatorNew),
            VariableName.GameStateSlot = game.GameState, VariableName.TagManagerSlot = game.CountryTags);
        Entry = (delegate* unmanaged<nint, nint, nint, nint, byte, nint>)at;
        _hook = Patches.Hook<EvaluateFn>(at, Evaluate);
    });

    /// <summary>
    /// What the game's own evaluation calls, each from its first byte: the formula, the scope's country, the two token
    /// lookups with the fields they read, the temporary map and the slot of the thread storage, and the variable map's
    /// resolution. Throws when the game's code is not shaped that way.
    /// </summary>
    internal static void Read(nint at)
    {
        static nint Callee(nint a, int offset)
        {
            if (*(byte*)(a + offset) != 0xE8) throw new InvalidOperationException($"the game's evaluation does not call at +{offset:X}");
            return a + offset + 5 + *(int*)(a + offset + 1);
        }
        static void Expect(nint a, int offset, byte[] opcode)
        {
            for (var i = 0; i < opcode.Length; i++)
                if (*(byte*)(a + offset + i) != opcode[i]) throw new InvalidOperationException($"the game's evaluation at +{offset:X} is not {Convert.ToHexString(opcode)}");
        }
        static int Displacement(nint a, int offset, params byte[] opcode)
        {
            Expect(a, offset, opcode);
            return *(int*)(a + offset + opcode.Length);
        }
        static int Small(nint a, int offset, params byte[] opcode)
        {
            Expect(a, offset, opcode);
            return *(sbyte*)(a + offset + opcode.Length);
        }
        static nint Address(nint a, int offset, params byte[] opcode)
        {
            Expect(a, offset, opcode);
            return a + offset + opcode.Length + 4 + *(int*)(a + offset + opcode.Length);
        }
        Formula = (delegate* unmanaged<nint, nint, nint, nint>)Callee(at, 0x121);
        var country = Callee(at, 0x13C);
        if (country != Callee(at, 0x22E)) throw new InvalidOperationException("the game's evaluation does not take its country from one function");
        CountryOf = (delegate* unmanaged<nint, nint>)country;
        MioManager = Displacement(at, 0x144, 0x48, 0x8B, 0x88);
        FindMio = (delegate* unmanaged<nint, uint, nint>)Callee(at, 0x14B);
        SpManager = Displacement(at, 0x233, 0x48, 0x8B, 0x88);
        SpTable = Small(at, 0x23D, 0x48, 0x8B, 0x49);
        FindSp = (delegate* unmanaged<nint, uint, nint>)Callee(at, 0x241);
        TempVarMap = (delegate* unmanaged<nint>)Callee(at, 0x2B4);
        TlsIndex = Address(at, 0x5A, 0x8B, 0x0D);
        Resolve = (delegate* unmanaged<nint, nint, int*, int*, nint, nint, nint, nint, nint, nint, nint>)Callee(at, 0x38C);
    }

    private nint Evaluate(nint value, nint output, nint scope, nint index, byte fifth) =>
        TryEvaluate((byte*)value, output, scope, (byte*)index, fifth) ? output : _hook!.OriginalFunction(value, output, scope, index, fifth);

    /// <summary>
    /// The thread's temporary variable map (the storage's +0x30 while its flag at +0x20E8 is set), else what the game's
    /// own getter says.
    /// </summary>
    internal static nint Temporary(nint storage)
    {
        if (storage != 0 && *(byte*)(storage + TemporaryFlag) != 0) return storage + 0x30;
        return TempVarMap();
    }

    /// <summary>
    /// The value of the scripted value in <paramref name="output"/>: false when the game's own function has to say.
    /// </summary>
    internal static bool TryEvaluate(byte* value, nint output, nint scope, byte* index, byte fifth)
    {
        if (value[Constant] != 0)
        {
            *(long*)output = *(long*)(value + NumberAt);
            return true;
        }
        if (value[11] != 0) return false;
        var formula = *(byte**)(value + FormulaAt);
        if (formula != null)
        {
            if (*(int*)(formula + Nodes) == 0)
            {
                *(long*)output = *(long*)(formula + Base);
                return true;
            }
            Formula((nint)formula, output, scope);
            return true;
        }
        var mioToken = *(uint*)(value + MioToken);
        if (mioToken != NoToken)
        {
            var country = scope != 0 ? CountryOf(scope + 8) : 0;
            var manager = country != 0 ? *(nint*)(country + MioManager) : 0;
            var mio = manager != 0 ? FindMio(manager, mioToken) : 0;
            if (mio == 0) return false;
            *(long*)output = *(uint*)(mio + 0xC) | MioFlag;
            return true;
        }
        var spToken = *(uint*)(value + SpToken);
        if (spToken != NoToken)
        {
            var country = scope != 0 ? CountryOf(scope + 8) : 0;
            var manager = country != 0 ? *(nint*)(country + SpManager) : 0;
            var table = manager != 0 ? *(nint*)(manager + SpTable) : 0;
            if (table == 0) return false;
            var project = FindSp(table, spToken);
            *(long*)output = project != 0 ? *(uint*)(project + 0xC) | SpFlag : 0;
            return true;
        }
        // The micro-optimised path knows a constant default and a special token; what it leaves goes to the fallback.
        if (ScriptValueMicro.Ready && ScriptValueMicro.TryEvaluate(value, output, scope, index, fifth)) return true;
        return Variable(value, output, scope, index, fifth);
    }

    /// <summary>
    /// A variable's value: its name (the base, what the prefix evaluates to, a caret and the index's number or "num")
    /// built on the stack, looked up in the thread's temporary map, then in the scope's variable map when the base is
    /// not a dynamic one. False when the game's own function has to say: a fifth argument, the flag at +0xA, a default,
    /// a base longer than 108, a prefix that is none of the three kinds, no temporary map to check, or a dynamic variable.
    /// </summary>
    internal static bool Variable(byte* value, nint output, nint scope, byte* index, byte fifth)
    {
        if (fifth != 0 || value[0xA] != 0 || *(nint*)(value + Default) != 0) return false;
        var baseLength = *(long*)(value + NameLength);
        if (baseLength == 0 || baseLength > LongestBase) return false;
        var temporaryOnly = value[0xE] != 0;
        var checkTemporary = temporaryOnly || *(int*)(value + 0x64) == 0;
        var canScope = !temporaryOnly && Resolve != null;
        if (!checkTemporary && !canScope) return false;
        var basePointer = *(ulong*)(value + NameCapacity) > 15 ? *(byte**)(value + Name) : value + Name;
        var prefix = *(byte**)(value + Prefix);
        var indexValue = index != null ? index : *(byte**)(value + Index);

        // The name on the stack: the base, the prefix, a caret and the index; the last 24 bytes are kept for the index.
        byte* room = stackalloc byte[NameRoom];
        var length = (int)baseLength;
        new ReadOnlySpan<byte>(basePointer, length).CopyTo(new Span<byte>(room, NameRoom));
        if (prefix != null || indexValue != null)
        {
            if (prefix != null)
            {
                var gameState = VariableName.GameStateSlot != 0 ? *(nint*)VariableName.GameStateSlot : 0;
                var tagManager = VariableName.TagManagerSlot != 0 ? *(nint*)VariableName.TagManagerSlot : 0;
                if (!VariableName.PrefixText(Number(prefix, scope), gameState, tagManager, new Span<byte>(room + length, NameRoom - length - IndexRoom), out var prefixLength))
                    return false;
                length += prefixLength;
            }
            if (indexValue != null)
            {
                room[length++] = (byte)'^';
                if (indexValue[IsNum] != 0)
                {
                    room[length++] = (byte)'n';
                    room[length++] = (byte)'u';
                    room[length++] = (byte)'m';
                }
                else length += VariableName.Write(new Span<byte>(room + length, NameRoom - length), (int)(Number(indexValue, scope) / 100000));
            }
        }

        var hash = 0u;
        var hasHash = false;
        var temporaryOk = true;
        if (checkTemporary)
        {
            var temporary = Temporary(Storage());
            if (temporary == 0) temporaryOk = false;
            else
            {
                if (*(int*)(temporary + 0x20) > 0)
                {
                    hash = VarMap.Hash(room, length);
                    hasHash = true;
                    var hit = VarMap.Probe(temporary + MapAt, room, (ulong)length, hash);
                    if (hit != 0)
                    {
                        *(long*)output = *(long*)(hit + BucketValue);
                        return true;
                    }
                }
                if (temporaryOnly)
                {
                    *(long*)output = 0;
                    return true;
                }
            }
        }
        if (!temporaryOk || !canScope) return false;
        var map = ResolveFast(value, scope);
        if (map == 0)
        {
            *(long*)output = 0;
            return true;
        }
        var dynamic = *(nint*)(map + Dynamic);
        if (VariableName.Find(dynamic, new ReadOnlySpan<byte>(basePointer, (int)baseLength)) != 0) return false;
        if (*(int*)(map + 0x20) > 0)
        {
            if (!hasHash) hash = VarMap.Hash(room, length);
            var hit = VarMap.Probe(map + MapAt, room, (ulong)length, hash);
            if (hit != 0)
            {
                *(long*)output = *(long*)(hit + BucketValue);
                return true;
            }
        }
        *(long*)output = 0;
        return true;
    }

    /// <summary>The thread's storage of the game's local variables, or 0 without the slot.</summary>
    internal static nint Storage() => TlsIndex != 0 ? (*(nint**)(Instructions.ThreadBlock() + 0x58))[(uint)*(nint*)TlsIndex] : 0;

    /// <summary>The scope's variable map of a scripted value: found without the game where the value allows it, else through its resolution.</summary>
    internal static nint ResolveFast(byte* value, nint scope) => VariableMapInline.Ready ? VariableMapInline.Resolve(value, scope) : ResolveVanilla(value, scope);

    /// <summary>
    /// The scope's variable map of a scripted value through the game's resolution, with room for the two counts and
    /// what it finds of the scope.
    /// </summary>
    internal static nint ResolveVanilla(byte* value, nint scope)
    {
        int a = 0, b = 0;
        var words = stackalloc long[6];
        new Span<long>(words, 6).Clear();
        return Resolve((nint)value, scope, &a, &b, (nint)words, (nint)(words + 1), (nint)(words + 2), (nint)(words + 3), (nint)(words + 4), (nint)(words + 5));
    }

    /// <summary>A scripted value's number: its constant, or what the evaluation answers for it under the scope.</summary>
    internal static long Number(byte* value, nint scope)
    {
        if (value[Constant] != 0) return *(long*)(value + NumberAt);
        long number = 0;
        Entry((nint)value, (nint)(&number), scope, 0, 0);
        return number;
    }
}
