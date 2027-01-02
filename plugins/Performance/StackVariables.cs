using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A variable got or created, and one cleared, by the name built on the stack. The game makes a string per part of
/// the name and goes through its asserts; here the base alone (1 to 191 bytes) is the name, or the name with its
/// prefix and index is built once in 240 bytes, the default is read or evaluated, and the map's own insert-or-get
/// or erase is asked with it. The trigger log on, a constant value, the flag at +0xA or +0xB, a base that is not
/// 1 to 191 bytes, or a prefix of another kind is the game's own function; so is a clear whose scope has no map.
/// </summary>
internal sealed unsafe class StackVariables
{
    [Function(CallingConventions.Microsoft)] internal delegate nint GetOrCreateFn(nint value, nint variables, nint scope, nint index);
    [Function(CallingConventions.Microsoft)] internal delegate void ClearFn(nint value, nint scope, nint index);

    // A scripted value: whether it is a constant (+9), the flags at +0xA and +0xB, its default (+0x48), its name's
    // length (+0x80), its prefix (+0x90) and its own index (+0xA0).
    private const int Constant = 9, Flag = 0xA, Profiler = 0xB, Default = 0x48, NameLength = 0x80, Prefix = 0x90, Index = 0xA0, Number = 0x40;
    private const int LongestBase = 192, NameRoom = 240;

    private IHook<GetOrCreateFn>? _get;
    private IHook<ClearFn>? _clear;
    /// <summary>The trigger log's flag, as the triggers' evaluation reads it.</summary>
    internal static nint TriggerLog;

    internal void Install(Logger log) => Part.Try(log, "the variables got, created and cleared by their names", () =>
    {
        var game = TriggerJit.Game ?? JitLayout.Resolve();
        var at = Sig.Find(Signatures.ScriptedValue);
        // The evaluation's own entry, its resolution of the scope's variable map and the layout of the names.
        ScriptValue.Read(at);
        ScriptValue.Entry = (delegate* unmanaged<nint, nint, nint, nint, byte, nint>)at;
        VariableName.Layout = VariableName.Read(Sig.Find(Signatures.VariableNameBuild), at, Sig.Find(Signatures.OperatorNew),
            VariableName.GameStateSlot = game.GameState, VariableName.TagManagerSlot = game.CountryTags);
        TriggerLog = game.TriggerLogFlag;
        GetOrIns = (delegate* unmanaged<nint, nint, long, nint>)Sig.Find(Signatures.VarMapInsertOrGet);
        Erase = (delegate* unmanaged<nint, nint, void>)Sig.Find(Signatures.VarMapClearArray);
        _get = Patches.Hook<GetOrCreateFn>(Sig.Find(Signatures.GetOrCreateVariable), GetOrCreate);
        _clear = Patches.Hook<ClearFn>(Sig.Find(Signatures.ClearVariable), Clear);
    });

    /// <summary>CVariableMap::InsertOrGet(variable map, key: the name's bytes and length, fallback) -> the place of the value.</summary>
    internal static delegate* unmanaged<nint, nint, long, nint> GetOrIns;
    /// <summary>CVariableMap::ClearArray(variable map, key: the name's bytes and length).</summary>
    internal static delegate* unmanaged<nint, nint, void> Erase;

    private static bool Logging => TriggerLog != 0 && *(byte*)TriggerLog != 0;

    private nint GetOrCreate(nint value, nint variables, nint scope, nint index) =>
        TryGetOrCreate((byte*)value, variables, scope, (byte*)index, out var place) ? place : _get!.OriginalFunction(value, variables, scope, index);

    /// <summary>
    /// The place of the variable's value in <paramref name="place"/>: false when the game's own function has to say.
    /// A default is read from its constant or evaluated through the entry, as the game does.
    /// </summary>
    internal static bool TryGetOrCreate(byte* value, nint variables, nint scope, byte* index, out nint place)
    {
        place = 0;
        if (value == null || variables == 0 || GetOrIns == null || value[Constant] != 0 || value[Flag] != 0 || value[Profiler] != 0 || Logging) return false;
        // The name's room is this frame's: the map's own function is called with it.
        byte* room = stackalloc byte[NameRoom];
        if (!Name(value, scope, index, room, out var text, out var length)) return false;
        long fallback = 0;
        var def = *(byte**)(value + Default);
        if (def != null)
        {
            if (ScriptValue.Entry == null && def[Constant] == 0) return false;
            fallback = ScriptValue.Number(def, scope);
        }
        var key = stackalloc long[2];
        key[0] = (long)text;
        key[1] = length;
        place = GetOrIns(variables, (nint)key, fallback);
        return true;
    }

    private void Clear(nint value, nint scope, nint index)
    {
        if (!TryClear((byte*)value, scope, (byte*)index)) _clear!.OriginalFunction(value, scope, index);
    }

    /// <summary>Takes the variable out of the scope's map: false when the game's own function has to say.</summary>
    internal static bool TryClear(byte* value, nint scope, byte* index)
    {
        if (value == null || ScriptValue.Resolve == null || Erase == null || Logging) return false;
        var map = ScriptValue.ResolveFast(value, scope);
        if (map == 0) return false;
        byte* room = stackalloc byte[NameRoom];
        if (!Name(value, scope, index, room, out var text, out var length)) return false;
        var key = stackalloc long[2];
        key[0] = (long)text;
        key[1] = length;
        Erase(map, (nint)key);
        return true;
    }

    /// <summary>
    /// The variable's name: the base itself when it has neither prefix nor index (the index given, else its own),
    /// else the name built once in the caller's <paramref name="room"/>.
    /// </summary>
    private static bool Name(byte* value, nint scope, byte* index, byte* room, out byte* text, out long length)
    {
        text = null;
        length = 0;
        ScriptValueMicro.Parts(value, index, out var prefix, out var indexValue);
        if (prefix == null && indexValue == null)
        {
            length = *(long*)(value + NameLength);
            if (length == 0 || length >= LongestBase) return false;
            text = *(ulong*)(value + 0x88) > 15 ? *(byte**)(value + 0x70) : value + 0x70;
            return text != null;
        }
        if (!ScriptValueMicro.BuildName(value, scope, indexValue, room, out var built)) return false;
        text = room;
        length = built;
        return true;
    }
}
