using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A country's trade list brought in line with its states (0xD1D4D0): the entries (16 bytes, the list at +0x7B8) whose
/// state is no longer controlled by their tag, or whose controller is among the country's banned tags, are destroyed
/// and erased; then every state of the country (the array at +0x460) that may trade and has no item yet gets one (made
/// by the game's constructor, appended to the list at +0x710 as the game grows it); last the items whose state is not
/// controlled by the country go, the last item taking the place. The game looks every state up among all the items:
/// here the items' states sit in a hash table (a list of 12 or more and at most 640 with the states), or, with the
/// thread's set, a state already there is known by its id at once and the eligibility is not asked for it.
/// </summary>
internal sealed unsafe class StateTradeSync
{
    [Function(CallingConventions.Microsoft)] private delegate void SyncFn(byte* self);

    // mov ecx,3F8h; call rel32: the operator new an item is made by.
    private static ReadOnlySpan<byte> CreateCall => [0xB9, 0xF8, 0x03, 0x00, 0x00, 0xE8];
    // mov r8,rbx; mov rdx,r12; mov rcx,rax; call rel32: the item's constructor (the memory, the owner's tag, the state).
    private static ReadOnlySpan<byte> ItemCall => [0x4C, 0x8B, 0xC3, 0x49, 0x8B, 0xD4, 0x48, 0x8B, 0xC8, 0xE8];
    // movsxd rcx,r15d; shl rcx,4; add rcx,[rbx]; call rel32: an entry's destructor; then mov edx,r15d; mov rcx,rbx; call rel32: the erase.
    private static ReadOnlySpan<byte> DestroyCall => [0x49, 0x63, 0xCF, 0x48, 0xC1, 0xE1, 0x04, 0x48, 0x03, 0x0B, 0xE8];
    private static ReadOnlySpan<byte> EraseCall => [0x41, 0x8B, 0xD7, 0x48, 0x8B, 0xCB, 0xE8];
    // cmp byte ptr [rbx+1B4h],0; jne; mov rcx,rbx; call rel32: whether the state has an active resource item.
    private static ReadOnlySpan<byte> ActiveCall => [0x80, 0xBB, 0xB4, 0x01, 0x00, 0x00, 0x00, 0x75, 0x10, 0x48, 0x8B, 0xCB, 0xE8];

    private const int Table = 1024, Least = 12, Most = 640, Ids = 65536;

    private static JitLayout _game = null!;
    private static nint _create, _item, _destroy, _erase, _active;
    private static bool _opt;
    private IHook<SyncFn>? _hook;

    /// <summary>The thread's set of the states in the list: by a state's id, when it was last seen and which state.</summary>
    [ThreadStatic] private static uint[]? _generations;
    [ThreadStatic] private static nint[]? _seen;
    [ThreadStatic] private static int _capacity;
    [ThreadStatic] private static uint _generation;

    /// <summary>Installs the sync only when <paramref name="hash"/> is on; <paramref name="opt"/> chooses the thread's set over the hash table.</summary>
    internal void Install(Logger log, bool hash, bool opt)
    {
        _opt = opt;
        if (!hash) return;
        Part.Try(log, "the game's layout for the state trade sync", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the state trade sync", () =>
        {
            var at = Sig.Find(Signatures.StateTradeSync);
            (_create, _item, _destroy, _erase, _active) = Parts(at);
            _hook = Patches.Hook<SyncFn>(at, Sync);
        });
    }

    /// <summary>
    /// The operator new, the item's constructor, an entry's destructor, the erase and the active resource item ask the
    /// function at <paramref name="at"/> calls, each read from its first 0x490 bytes where its call lies once.
    /// </summary>
    internal static (nint Create, nint Item, nint Destroy, nint Erase, nint Active) Parts(nint at)
    {
        var code = new ReadOnlySpan<byte>((byte*)at, 0x490);
        // Each call's target: the byte of its rel32 and where the call ends.
        static nint Target(nint at, ReadOnlySpan<byte> code, int call) => at + call + 5 + MemoryMarshal.Read<int>(code[(call + 1)..]);
        static int Once(ReadOnlySpan<byte> code, ReadOnlySpan<byte> pattern)
        {
            var i = code.IndexOf(pattern);
            if (i < 0 || code[(i + 1)..].IndexOf(pattern) >= 0) throw new InvalidOperationException("the state trade sync does not call its helpers as expected");
            return i;
        }
        var destroy = Once(code, DestroyCall);
        // The erase's call follows the destructor's by its four bytes of distance.
        var erase = destroy + DestroyCall.Length + 4;
        if (!code[erase..].StartsWith(EraseCall)) throw new InvalidOperationException("the state trade sync does not erase the entry it destroys");
        return (Target(at, code, Once(code, CreateCall) + CreateCall.Length - 1), Target(at, code, Once(code, ItemCall) + ItemCall.Length - 1), Target(at, code, destroy + DestroyCall.Length - 1),
            Target(at, code, erase + EraseCall.Length - 1), Target(at, code, Once(code, ActiveCall) + ActiveCall.Length - 1));
    }

    private void Sync(byte* self)
    {
        var state = *(nint*)_game.GameState;
        if (state == 0)
        {
            _hook!.OriginalFunction(self);
            return;
        }
        var tags = *(int**)(state + _game.TagToIndex);
        var countries = *(byte***)(state + _game.Countries);
        var tag = *(uint*)(self + 0x20);
        var index = Index(tags, tag);
        var diplomacy = *(byte**)(countries[index] + 0xF88);

        // The entries whose state is no longer their tag's, or whose controller is banned.
        var banned = *(uint**)(diplomacy + 0x98);
        var bannedCount = *(int*)(diplomacy + 0xA4);
        var entries = self + 0x7B8;
        for (var i = 0; i < *(int*)(self + 0x7C4); i++)
        {
            var entry = *(byte**)entries + i * 16L;
            var controller = *(uint*)(*(byte**)(*(nint*)entry + 0x80) + 0xCC);
            var entryTag = *(uint*)(entry + 8);
            var remove = entryTag != controller && (entryTag == 0 || controller == 0 || Index(tags, entryTag) != Index(tags, controller));
            if (!remove && bannedCount > 0)
            {
                var entryIndex = Index(tags, entryTag);
                for (var j = 0; j < bannedCount; j++)
                    if (banned[j] == entryTag || entryTag != 0 && banned[j] != 0 && Index(tags, banned[j]) == entryIndex)
                    {
                        remove = true;
                        break;
                    }
            }
            if (!remove) continue;
            ((delegate* unmanaged<byte*, void>)_destroy)(entry);
            ((delegate* unmanaged<byte*, int, void>)_erase)(entries, i);
            i--;
        }

        // Every state of the country that may trade and has no item yet gets one.
        var states = *(byte***)(countries[index] + 0x460);
        var stateCount = *(int*)(countries[index] + 0x46C);
        if (stateCount > 0 && states != null)
        {
            if (_opt) AddMarked(self, states, stateCount);
            else Add(self, states, stateCount);
        }

        // The items whose state is not the country's go: the last one takes the place.
        for (var i = 0; i < *(int*)(self + 0x71C); i++)
        {
            var items = *(byte***)(self + 0x710);
            var item = items[i];
            var controller = *(uint*)(*(byte**)(item + 0x80) + 0xCC);
            if (tag == controller || tag != 0 && controller != 0 && Index(tags, controller) == index) continue;
            var count = *(int*)(self + 0x71C);
            items[i] = items[count - 1];
            if (count != 0) *(int*)(self + 0x71C) = count - 1;
            ((delegate* unmanaged<byte*, uint, void>)(*(nint**)item)[0])(item, 1);
            i--;
        }
    }

    /// <summary>A tag's country: the tag table's entry, the tag 0 the country 0.</summary>
    private static int Index(int* tags, uint tag) => tag == 0 ? 0 : tags[(int)tag];

    /// <summary>
    /// Whether a state may trade: its definition's count at 0x104 is positive, one of its 16-byte resources at 0x1C0
    /// has a positive value, its byte at 0x1B4 is set, or it has an active resource item (the game's ask).
    /// </summary>
    internal static bool Eligible(byte* state, nint active)
    {
        if (*(int*)(*(byte**)(state + 0x30) + 0x104) > 0 || *(byte*)(state + 0x1B4) != 0) return true;
        var resources = *(byte**)(state + 0x1C0);
        for (var r = 0; r < *(int*)(state + 0x1CC); r++)
            if (*(long*)(resources + r * 16L) > 0) return true;
        return ((delegate* unmanaged<byte*, byte>)active)(state) != 0;
    }

    /// <summary>A state's place in the hash table: the top ten bits of its address times the golden ratio's complement.</summary>
    internal static int Slot(nint state) => (int)(unchecked((ulong)state * 0x9E3779B97F4A7C15UL) >> 54) & (Table - 1);

    /// <summary>Puts a state into the table (linear probing); a state already there is left as it is.</summary>
    internal static void Put(Span<nint> table, nint state)
    {
        var slot = Slot(state);
        while (table[slot] != 0 && table[slot] != state) slot = (slot + 1) & (Table - 1);
        table[slot] = state;
    }

    /// <summary>Whether the state is in the table.</summary>
    internal static bool In(Span<nint> table, nint state)
    {
        for (var slot = Slot(state); table[slot] != 0; slot = (slot + 1) & (Table - 1))
            if (table[slot] == state) return true;
        return false;
    }

    /// <summary>Whether the list at +0x710 has an item for the state (the game's scan).</summary>
    private static bool There(byte* self, byte* state)
    {
        var items = *(byte**)(self + 0x710);
        var end = items + *(int*)(self + 0x71C) * 8L;
        for (; items != end; items += 8)
            if (*(byte**)(*items + 0x80) == state) return true;
        return false;
    }

    /// <summary>
    /// Every state that may trade and has no item yet gets one. The items' states sit in a hash table when the list
    /// has 12 or more and with the states at most 640; a shorter list is scanned as the game does.
    /// </summary>
    private static void Add(byte* self, byte** states, int count)
    {
        var items = *(nint**)(self + 0x710);
        var size = *(int*)(self + 0x71C);
        var hash = size >= Least && size + count <= Most;
        Span<nint> table = hash ? stackalloc nint[Table] : [];
        if (hash)
        {
            table.Clear();
            for (var k = 0; k < size; k++) Put(table, *(nint*)(items[k] + 0x80));
        }
        for (var si = 0; si < count; si++)
        {
            var state = (byte*)states[si];
            if (hash ? In(table, (nint)state) : There(self, state)) continue;
            if (!Eligible(state, _active)) continue;
            Append(self, state);
            if (hash) Put(table, (nint)state);
        }
    }

    /// <summary>
    /// The same over the thread's set: the items' states are marked for this pass by their ids (0x58), a state seen
    /// this pass with its own address is there at once, and one not seen that may trade gets an item without the scan;
    /// a list with an item without its state, or two states under one id, is the hash table's way.
    /// </summary>
    private static void AddMarked(byte* self, byte** states, int count)
    {
        var generation = Next();
        var items = *(nint**)(self + 0x710);
        var size = *(int*)(self + 0x71C);
        var marked = size <= 0 || items != null;
        for (var k = 0; marked && k < size; k++)
        {
            var key = items[k] != 0 ? *(nint*)(items[k] + 0x80) : 0;
            var id = key != 0 ? *(int*)(key + 0x58) : -1;
            if (id < 0 || id >= Ids || (id >= _capacity && !Room(id + 1)) || _generations![id] == generation && _seen![id] != key)
            {
                marked = false;
                break;
            }
            _generations![id] = generation;
            _seen![id] = key;
        }
        if (!marked)
        {
            Add(self, states, count);
            return;
        }
        for (var si = 0; si < count; si++)
        {
            var state = (byte*)states[si];
            var id = *(int*)(state + 0x58);
            if (id >= 0 && id < _capacity && _generations![id] == generation && _seen![id] == (nint)state) continue;
            if (!Eligible(state, _active)) continue;
            if (id < 0 || id >= Ids || (id >= _capacity && !Room(id + 1)) || _generations![id] == generation && _seen![id] != (nint)state)
            {
                if (There(self, state)) continue;
                Append(self, state);
            }
            else
            {
                Append(self, state);
                _generations![id] = generation;
                _seen![id] = (nint)state;
            }
        }
    }

    /// <summary>The next pass's mark: when the counter wraps, the set is cleared.</summary>
    private static uint Next()
    {
        if (++_generation == 0)
        {
            if (_capacity > 0) Array.Clear(_generations!);
            _generation = 1;
        }
        return _generation;
    }

    /// <summary>Makes room for ids below <paramref name="need"/>: the set doubles from 2048 up to 65536, what it has kept.</summary>
    private static bool Room(int need)
    {
        if (need <= _capacity) return true;
        if (need > Ids) return false;
        var more = _capacity > 0 ? _capacity : 2048;
        while (more < need) more <<= 1;
        var generations = new uint[more];
        var seen = new nint[more];
        if (_capacity > 0)
        {
            Array.Copy(_generations!, generations, _capacity);
            Array.Copy(_seen!, seen, _capacity);
        }
        _generations = generations;
        _seen = seen;
        _capacity = more;
        return true;
    }

    /// <summary>
    /// A new item for the state at the end of the list at +0x710: made by the game's constructor, null when the memory
    /// was not had. A full list is grown to the room the game gives it through its allocator, the old array freed after
    /// the copy.
    /// </summary>
    private static void Append(byte* self, byte* state)
    {
        var memory = (byte*)((delegate* unmanaged<nint, nint>)_create)(0x3F8);
        var item = memory != null ? (byte*)((delegate* unmanaged<byte*, byte*, byte*, byte*>)_item)(memory, self + 0x20, state) : null;
        var items = *(byte**)(self + 0x710);
        var room = *(int*)(self + 0x718);
        var size = *(int*)(self + 0x71C);
        if (size != room)
        {
            *(byte**)(items + size * 8L) = item;
            *(int*)(self + 0x71C) = size + 1;
            return;
        }
        var more = (int)(room * 1.5f);
        if (size + 1 > more) more = size + 1;
        var allocator = *(nint*)(self + 0x720);
        var table = *(nint**)allocator;
        var grown = (byte*)((delegate* unmanaged<nint, nint, nint, nint>)table[1])(allocator, (nint)(more * 8), 8);
        *(byte**)(grown + size * 8L) = item;
        Buffer.MemoryCopy(items, grown, (ulong)(size * 8), (ulong)(size * 8));
        *(int*)(self + 0x71C) = 0;
        ((delegate* unmanaged<nint, nint, void>)table[2])(allocator, (nint)items);
        *(byte**)(self + 0x710) = grown;
        *(int*)(self + 0x718) = more;
        *(int*)(self + 0x71C) = size + 1;
    }
}
