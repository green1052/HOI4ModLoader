using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The is-in-array trigger: whether an array variable holds a value. The game asks the array's scripted value for
/// each index under an index scope, building the name and checking the dynamic names again per element. Here the size
/// and the target are asked once, the start of the name (the base, what the prefix evaluates to, a caret) is built
/// once on the stack, and each index's name is probed in the thread's temporary map, then in the scope's map. An
/// array that is not a plain variable (a formula, a token, the flag at +0xA, a default, a base longer than 108 or a
/// prefix of another kind), a dynamic variable, or no temporary map to check is the game's own function.
/// </summary>
internal sealed unsafe class IsInArray
{
    [Function(CallingConventions.Microsoft)] internal delegate byte EvaluateFn(nint trigger, nint scope);

    // The trigger: the array's scripted value (+0x58), the size (+0x128) and the target (+0x1F8). A scripted value: whether
    // it is a constant (+9), the flag at +0xA, the one at +0xB, its formula (+0xA8), the two tokens (+0x34, +0x38), its default
    // (+0x48), the "temporary only" (+0xE), the chain's count (+0x64), its name (+0x70, its length +0x80, its capacity +0x88),
    // its prefix (+0x90) and the "num" index (+0x98).
    private const int Array = 0x58, Size = 0x128, Target = 0x1F8;
    private const int Constant = 9, Flag = 0xA, Profiler = 0xB, TemporaryOnly = 0xE, Mio = 0x34, Sp = 0x38, Default = 0x48, Formula = 0xA8, Chain = 0x64,
        Name = 0x70, NameLength = 0x80, NameCapacity = 0x88, Prefix = 0x90, IsNum = 0x98;
    private const uint NoToken = 0x4C17;
    private const int LongestBase = 108, NameRoom = 160, IndexRoom = 24, Count = 0x20;

    private IHook<EvaluateFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the is-in-array trigger", () =>
    {
        var game = TriggerJit.Game ?? JitLayout.Resolve();
        var at = Sig.Find(Signatures.ScriptedValue);
        // The evaluation's own entry, its resolution of the scope's variable map, its temporary map and the layout of the names.
        ScriptValue.Read(at);
        ScriptValue.Entry = (delegate* unmanaged<nint, nint, nint, nint, byte, nint>)at;
        VariableName.Layout = VariableName.Read(Sig.Find(Signatures.VariableNameBuild), at, Sig.Find(Signatures.OperatorNew),
            VariableName.GameStateSlot = game.GameState, VariableName.TagManagerSlot = game.CountryTags);
        _hook = Patches.Hook<EvaluateFn>(Sig.Find(Signatures.IsInArrayTrigger), Evaluate);
    });

    private byte Evaluate(nint trigger, nint scope) => TryEvaluate((byte*)trigger, scope, out var result) ? result : _hook!.OriginalFunction(trigger, scope);

    /// <summary>
    /// Whether the array of the trigger holds the target, in <paramref name="result"/>: false when the game's own
    /// function has to say. The temporary map is looked at first when the array is temporary-only or its chain is empty;
    /// with nothing in either map the answer is whether the target is zero, as it is for the game.
    /// </summary>
    internal static bool TryEvaluate(byte* trigger, nint scope, out byte result)
    {
        result = 0;
        var count = (int)(ScriptValue.Number(trigger + Size, scope) / 100000);
        if (count <= 0) return true;
        var target = ScriptValue.Number(trigger + Target, scope);
        var array = trigger + Array;
        if (array[Constant] != 0 || array[Profiler] != 0 || *(nint*)(array + Formula) != 0 || *(uint*)(array + Mio) != NoToken || *(uint*)(array + Sp) != NoToken ||
            array[Flag] != 0 || *(nint*)(array + Default) != 0) return false;
        var baseLength = *(long*)(array + NameLength);
        var temporaryOnly = array[TemporaryOnly] != 0;
        if (baseLength == 0 || baseLength > LongestBase || !(temporaryOnly || ScriptValue.Resolve != null)) return false;
        var basePointer = *(ulong*)(array + NameCapacity) > 15 ? *(byte**)(array + Name) : array + Name;

        // The start of every element's name: the base, the prefix and the caret; the last 24 bytes are kept for the index.
        byte* room = stackalloc byte[NameRoom];
        var length = (int)baseLength;
        new ReadOnlySpan<byte>(basePointer, length).CopyTo(new Span<byte>(room, NameRoom));
        var prefix = *(byte**)(array + Prefix);
        if (prefix != null)
        {
            var gameState = VariableName.GameStateSlot != 0 ? *(nint*)VariableName.GameStateSlot : 0;
            var tagManager = VariableName.TagManagerSlot != 0 ? *(nint*)VariableName.TagManagerSlot : 0;
            if (!VariableName.PrefixText(ScriptValue.Number(prefix, scope), gameState, tagManager, new Span<byte>(room + length, NameRoom - length - IndexRoom), out var prefixLength))
                return false;
            length += prefixLength;
        }
        room[length++] = (byte)'^';

        var checkTemporary = temporaryOnly || *(int*)(array + Chain) == 0;
        var temporary = checkTemporary ? ScriptValue.Temporary(ScriptValue.Storage()) : 0;
        if (checkTemporary && temporary == 0) return false;
        var inTemporary = temporary != 0 && *(int*)(temporary + Count) > 0;
        nint map = 0;
        if (!temporaryOnly)
        {
            map = ScriptValue.ResolveFast(array, scope);
            if (map != 0 && VariableName.Find(*(nint*)(map + 0x30), new ReadOnlySpan<byte>(basePointer, (int)baseLength)) != 0) return false;
        }
        var inScope = map != 0 && *(int*)(map + Count) > 0;
        if (!inTemporary && !inScope)
        {
            result = target == 0 ? (byte)1 : (byte)0;
            return true;
        }

        var start = VarMap.Hash(room, length);
        for (var i = 0; i < count; i++)
        {
            // The index's number after the caret, hashed on from the start's hash.
            var written = VariableName.Write(new Span<byte>(room + length, NameRoom - length), i);
            var hash = start;
            for (var k = 0; k < written; k++) hash = (hash ^ room[length + k]) * VarMap.Prime;
            long value = 0;
            var found = false;
            if (inTemporary)
            {
                var hit = VarMap.Probe(temporary + VarMap.MapAt, room, (ulong)(length + written), hash);
                if (hit != 0) { value = *(long*)(hit + VarMap.Value); found = true; }
            }
            if (!found && inScope)
            {
                var hit = VarMap.Probe(map + VarMap.MapAt, room, (ulong)(length + written), hash);
                if (hit != 0) value = *(long*)(hit + VarMap.Value);
            }
            if (value == target)
            {
                result = 1;
                return true;
            }
        }
        return true;
    }
}
