using System.Runtime.InteropServices;
using HOI4ModLoader;

namespace Performance;

/// <summary>
/// The micro-optimised evaluation of a scripted variable (the reference's scriptval_micro_opts), tried before the
/// plain one gives up: a constant default is answered, a fifth argument's special token is found, and the name's
/// hash and the maps it is not a dynamic variable of are remembered. The name's hash comes from a table keyed by the
/// scripted value, continued over what the prefix and the index add; a bucket's own hash is compared before its
/// name; and each dynamic-names map is given a bit, so that a name known not to be in it is not looked up there
/// again. The trigger log on, a default that is not a constant or a temporary-only value with a default goes to
/// the plain path. What is remembered is dropped when another game world is loaded.
/// </summary>
internal static unsafe class ScriptValueMicro
{
    private const int Constant = 9, Formula = 0xA8, Mio = 0x34, Sp = 0x38, TemporaryOnly = 0xE, Default = 0x48, Chain = 0x64,
        Name = 0x70, NameLength = 0x80, NameCapacity = 0x88, Prefix = 0x90, Index = 0xA0, IsNum = 0x98, Number = 0x40, Dynamic = 0x30;
    private const uint NoToken = 0x4C17;
    private const int LongestBase = 192, NameRoom = 240, IndexRoom = 24;

    /// <summary>The count of dynamic-names maps remembered at most, each with its bit.</summary>
    internal const int MostMaps = 8;
    /// <summary>The count of remembered names, a power of two.</summary>
    internal const int Places = 16384;
    private const int KeyRoom = 96;
    private const ulong Golden = 0x9E3779B97F4A7C15;

    /// <summary>A remembered name: its state (the world's tag, or 1 while it is written), the dynamic maps it is not in, its hash, its length, whose it is, and its bytes.</summary>
    private struct Place
    {
        internal int State, Absent;
        internal uint Hash, Length;
        internal byte* Value, Text;
        internal fixed byte Key[KeyRoom];
    }

    /// <summary>A dynamic-names map as remembered: its address, its buckets and its size, which change together with its content.</summary>
    private struct Map
    {
        internal long Address, Buckets, Size;
    }

    private static Place* _places;
    private static Map* _maps;
    private static int _lock;
    private static int _epoch = 1;
    private static nint _world;
    internal static volatile bool Ready;
    /// <summary>The slot holding the game state, as the triggers see it: which world is loaded.</summary>
    internal static nint GameStateSlot;

    /// <summary>The flag of the trigger log, as the triggers' evaluation reads it.</summary>
    internal static nint TriggerLog;
    /// <summary>A scripted value's special token (value, scope) -> token, and its conversion (out, token) -> out.</summary>
    internal static delegate* unmanaged<byte*, nint, nint> SpecialToken;
    internal static delegate* unmanaged<nint, nint, nint> Convert;

    [ThreadStatic] private static long _lastMap, _lastBuckets;
    [ThreadStatic] private static long _lastSize;
    [ThreadStatic] private static int _lastEpoch, _lastBit;

    internal static void Install(Logger log) => Part.Try(log, "the scripted values' remembered names", () =>
    {
        var game = TriggerJit.Game ?? JitLayout.Resolve();
        Read((nint)ScriptValue.Entry, game.TriggerLogFlag);
        GameStateSlot = game.GameState;
        Prepare();
    });

    /// <summary>
    /// What the game's own evaluation calls for a fifth argument: the special token's lookup and its conversion, each
    /// from its first byte, and the trigger log's flag as the triggers' evaluation reads it. Throws when the game's
    /// code is not shaped that way.
    /// </summary>
    internal static void Read(nint at, nint triggerLog)
    {
        if (*(byte*)(at + 0x5BC) != 0xE8 || *(byte*)(at + 0x5CC) != 0xE8) throw new InvalidOperationException("the game's evaluation does not ask for its special token where it did");
        SpecialToken = (delegate* unmanaged<byte*, nint, nint>)(at + 0x5BC + 5 + *(int*)(at + 0x5BD));
        Convert = (delegate* unmanaged<nint, nint, nint>)(at + 0x5CC + 5 + *(int*)(at + 0x5CD));
        TriggerLog = triggerLog;
    }

    /// <summary>The two tables, empty, and the path ready: what the installation does, and what a test starts from.</summary>
    internal static void Prepare()
    {
        if (_places == null) _places = (Place*)NativeMemory.AllocZeroed((nuint)(Places * sizeof(Place)));
        if (_maps == null) _maps = (Map*)NativeMemory.AllocZeroed((nuint)(MostMaps * sizeof(Map)));
        new Span<Place>(_places, Places).Clear();
        new Span<Map>(_maps, MostMaps).Clear();
        Interlocked.Increment(ref _epoch);
        Ready = true;
    }

    /// <summary>
    /// Notes which game world is loaded, on every frame and tick: when another one is, no remembered name and no
    /// dynamic-names map is used again.
    /// </summary>
    internal static void Poll()
    {
        if (!Ready) return;
        var state = GameStateSlot != 0 ? *(nint*)GameStateSlot : 0;
        if (state == _world) return;
        _world = state;
        Lock();
        new Span<Map>(_maps, MostMaps).Clear();
        Unlock();
        Interlocked.Increment(ref _epoch);
    }

    /// <summary>
    /// The value of the scripted variable in <paramref name="output"/>: false when the plain path has to say. A name
    /// without prefix and index is the base itself, hashed from what is remembered of it; one with is built on the
    /// stack (a base under 192 bytes, the prefix, a caret and the index's number or "num") and the remembered hash is
    /// continued over what was added.
    /// </summary>
    internal static bool TryEvaluate(byte* value, nint output, nint scope, byte* index, byte fifth)
    {
        if (TriggerLog != 0 && *(byte*)TriggerLog != 0) return false;
        if (value[Constant] != 0 || value[11] != 0 || *(nint*)(value + Formula) != 0 || value[0xA] != 0 ||
            *(uint*)(value + Mio) != NoToken || *(uint*)(value + Sp) != NoToken) return false;
        var temporaryOnly = value[TemporaryOnly] != 0;
        var def = *(byte**)(value + Default);
        if (def != null && def[Constant] == 0) return false;
        if (temporaryOnly && def != null) return false;
        if (fifth != 0 && SpecialToken == null) return false;
        var checkTemporary = temporaryOnly || *(int*)(value + Chain) == 0;
        var canScope = !temporaryOnly && ScriptValue.Resolve != null;
        if (!checkTemporary && !canScope) return false;
        if (!Base(value, out var basePointer, out var baseLength)) return false;
        Parts(value, index, out var prefix, out var indexValue);
        if (prefix == null && indexValue == null)
            return Evaluate(value, output, scope, fifth, temporaryOnly, checkTemporary, canScope, def, basePointer, baseLength, basePointer, (ulong)baseLength, true);

        byte* room = stackalloc byte[NameRoom];
        if (!BuildName(value, scope, indexValue, room, out var length)) return false;
        return Evaluate(value, output, scope, fifth, temporaryOnly, checkTemporary, canScope, def, basePointer, baseLength, room, (ulong)length, false);
    }

    /// <summary>The base of a scripted variable's name: 1 to 191 bytes, where its string keeps them. False otherwise.</summary>
    internal static bool Base(byte* value, out byte* text, out long length)
    {
        length = *(long*)(value + NameLength);
        text = null;
        if (length == 0 || length >= LongestBase) return false;
        text = *(ulong*)(value + NameCapacity) > 15 ? *(byte**)(value + Name) : value + Name;
        return text != null;
    }

    /// <summary>The prefix (+0x90) and the index: the one given, else the value's own (+0xA0).</summary>
    internal static void Parts(byte* value, byte* index, out byte* prefix, out byte* indexValue)
    {
        prefix = *(byte**)(value + Prefix);
        indexValue = index != null ? index : *(byte**)(value + Index);
    }

    /// <summary>
    /// A name with its parts in <paramref name="room"/> (240 bytes): the base, what the prefix evaluates to (with 24
    /// bytes kept for the index), a caret and the index's number or "num"; <paramref name="length"/> is what was
    /// written. False when the base is not 1 to 190 bytes, the prefix is none of the three kinds, or it does not fit.
    /// </summary>
    internal static bool BuildName(byte* value, nint scope, byte* indexValue, byte* room, out int length)
    {
        length = 0;
        if (!Base(value, out var basePointer, out var baseLength)) return false;
        length = (int)baseLength;
        new ReadOnlySpan<byte>(basePointer, length).CopyTo(new Span<byte>(room, NameRoom));
        var prefix = *(byte**)(value + Prefix);
        if (prefix != null)
        {
            var gameState = VariableName.GameStateSlot != 0 ? *(nint*)VariableName.GameStateSlot : 0;
            var tagManager = VariableName.TagManagerSlot != 0 ? *(nint*)VariableName.TagManagerSlot : 0;
            if (!VariableName.PrefixText(ScriptValue.Number(prefix, scope), gameState, tagManager, new Span<byte>(room + length, NameRoom - length - IndexRoom), out var prefixLength))
                return false;
            length += prefixLength;
        }
        if (indexValue != null)
        {
            if (length + 16 >= NameRoom) return false;
            room[length++] = (byte)'^';
            if (indexValue[IsNum] != 0)
            {
                room[length++] = (byte)'n';
                room[length++] = (byte)'u';
                room[length++] = (byte)'m';
            }
            else length += VariableName.Write(new Span<byte>(room + length, NameRoom - length), (int)(ScriptValue.Number(indexValue, scope) / 100000));
        }
        return length < NameRoom;
    }

    /// <summary>
    /// The evaluation over a built name: the thread's temporary map, then the scope's map, each by one probe at the
    /// remembered hash; between them the dynamic names are searched once per map and remembered as not holding the
    /// base. A special token of a fifth argument is answered before the scope's map.
    /// </summary>
    private static bool Evaluate(byte* value, nint output, nint scope, byte fifth, bool temporaryOnly, bool checkTemporary, bool canScope,
        byte* def, byte* basePointer, long baseLength, byte* name, ulong length, bool staticBase)
    {
        var place = Remember(value, basePointer, baseLength, out var baseHash, out var tag, out var absent);
        uint hash = 0;
        var hasHash = false;
        if (staticBase) { hash = baseHash; hasHash = true; }
        if (checkTemporary)
        {
            var temporary = ScriptValue.Temporary(ScriptValue.Storage());
            if (temporary == 0) return false;
            if (*(int*)(temporary + 0x20) > 0)
            {
                if (!hasHash) { hash = Continue(baseHash, name + baseLength, length - (ulong)baseLength); hasHash = true; }
                var hit = VarMap.Probe(temporary + VarMap.MapAt, name, length, hash, true);
                if (hit != 0)
                {
                    *(long*)output = *(long*)(hit + VarMap.Value);
                    return true;
                }
            }
            if (temporaryOnly)
            {
                *(long*)output = 0;
                return true;
            }
        }
        if (!canScope) return false;
        var map = ScriptValue.ResolveFast(value, scope);
        if (map != 0)
        {
            var dynamic = *(nint*)(map + Dynamic);
            if (dynamic != 0)
            {
                var bit = DynamicBit(dynamic);
                if (!(bit >= 0 && place != null && (absent & (1u << bit)) != 0))
                {
                    if (VariableName.Find(dynamic, new ReadOnlySpan<byte>(basePointer, (int)baseLength)) != 0) return false;
                    if (bit >= 0 && place != null && Volatile.Read(ref place->State) == (int)tag && place->Value == value && place->Length == (uint)baseLength &&
                        new ReadOnlySpan<byte>(basePointer, (int)baseLength).SequenceEqual(new ReadOnlySpan<byte>(place->Key, (int)baseLength)))
                        Interlocked.Or(ref place->Absent, 1 << bit);
                }
            }
        }
        if (fifth != 0)
        {
            var token = SpecialToken(value, scope);
            if (token != 0)
            {
                if (Convert == null) return false;
                Convert(output, token);
                return true;
            }
        }
        if (map != 0 && *(int*)(map + 0x20) > 0)
        {
            if (!hasHash) hash = Continue(baseHash, name + baseLength, length - (ulong)baseLength);
            var hit = VarMap.Probe(map + VarMap.MapAt, name, length, hash, true);
            if (hit != 0)
            {
                *(long*)output = *(long*)(hit + VarMap.Value);
                return true;
            }
        }
        if (def != null)
        {
            *(long*)output = *(long*)(def + Number);
            return true;
        }
        *(long*)output = 0;
        return true;
    }

    /// <summary>The state of a scripted value's remembered place: the world's tag when its name is remembered, else 0 or 1.</summary>
    internal static int PlaceState(byte* value) => Volatile.Read(ref (_places + (int)((((ulong)value >> 4) * Golden) >> 50 & (uint)(Places - 1)))->State);

    /// <summary>The FNV-1a hash continued over the bytes after the base.</summary>
    internal static uint Continue(uint hash, byte* text, ulong length)
    {
        for (var i = 0UL; i < length; i++) hash = (hash ^ text[i]) * VarMap.Prime;
        return hash;
    }

    /// <summary>
    /// What is remembered of a scripted value's base name: its place when the same value with the same name was
    /// remembered in this world (or is now), else nothing; the hash is given either way. A base longer than 96
    /// bytes is never remembered.
    /// </summary>
    private static Place* Remember(byte* value, byte* basePointer, long baseLength, out uint hash, out uint tag, out uint absent)
    {
        tag = (uint)(Volatile.Read(ref _epoch) & 0x3FFFFFFF) + 2;
        absent = 0;
        if (baseLength > KeyRoom) { hash = VarMap.Hash(basePointer, (int)baseLength); return null; }
        var place = _places + (int)((((ulong)value >> 4) * Golden) >> 50 & (uint)(Places - 1));
        var state = Volatile.Read(ref place->State);
        if (state == (int)tag)
        {
            if (place->Value == value && place->Text == basePointer && place->Length == (uint)baseLength &&
                new ReadOnlySpan<byte>(basePointer, (int)baseLength).SequenceEqual(new ReadOnlySpan<byte>(place->Key, (int)baseLength)))
            {
                hash = place->Hash;
                absent = (uint)Volatile.Read(ref place->Absent);
                return place;
            }
            hash = VarMap.Hash(basePointer, (int)baseLength);
            return null;
        }
        var h = VarMap.Hash(basePointer, (int)baseLength);
        hash = h;
        if (state != 1 && Interlocked.CompareExchange(ref place->State, 1, state) == state)
        {
            place->Value = value;
            place->Text = basePointer;
            place->Length = (uint)baseLength;
            place->Hash = h;
            if (baseLength > 0) new ReadOnlySpan<byte>(basePointer, (int)baseLength).CopyTo(new Span<byte>(place->Key, (int)baseLength));
            Volatile.Write(ref place->Absent, 0);
            Volatile.Write(ref place->State, (int)tag);
            return place;
        }
        return null;
    }

    /// <summary>
    /// A dynamic-names map's bit: the one it was given in this world (by its address, buckets and size, as the
    /// thread last found it or as it is remembered), a new one when there is room, else -1.
    /// </summary>
    internal static int DynamicBit(nint map)
    {
        var buckets = (long)*(nint*)(map + 0x18);
        var size = *(long*)(map + 0x10);
        var epoch = Volatile.Read(ref _epoch);
        if ((long)map == _lastMap && buckets == _lastBuckets && size == _lastSize && epoch == _lastEpoch) return _lastBit;
        for (var i = 0; i < MostMaps; i++)
        {
            var address = (nint)Volatile.Read(ref _maps[i].Address);
            if (address == map)
            {
                if (Volatile.Read(ref _maps[i].Buckets) == (long)buckets && Volatile.Read(ref _maps[i].Size) == size) return Remember(i);
                return -1;
            }
            if (address == 0) break;
        }
        if (Interlocked.CompareExchange(ref _lock, 1, 0) != 0) return -1;
        int slot = -1;
        try
        {
            for (var i = 0; i < MostMaps; i++)
            {
                var address = Volatile.Read(ref _maps[i].Address);
                if (address == (long)map)
                {
                    slot = Volatile.Read(ref _maps[i].Buckets) == buckets && Volatile.Read(ref _maps[i].Size) == size ? i : -1;
                    break;
                }
                if (address == 0)
                {
                    Volatile.Write(ref _maps[i].Buckets, buckets);
                    Volatile.Write(ref _maps[i].Size, size);
                    Volatile.Write(ref _maps[i].Address, (long)map);
                    slot = i;
                    break;
                }
            }
        }
        finally { Volatile.Write(ref _lock, 0); }
        return slot >= 0 ? Remember(slot) : -1;

        int Remember(int bit)
        {
            _lastMap = (long)map; _lastBuckets = buckets; _lastSize = size; _lastEpoch = epoch; _lastBit = bit;
            return bit;
        }
    }

    private static void Lock()
    {
        var spin = new SpinWait();
        while (Interlocked.CompareExchange(ref _lock, 1, 0) != 0) spin.SpinOnce();
    }

    private static void Unlock() => Volatile.Write(ref _lock, 0);
}
