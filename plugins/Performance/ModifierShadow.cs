using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A modifier's value (CModifier::GetValue). A modifier's entries are 16 bytes each (an id, then a value), sorted by
/// id. Up to eight are looked through four at a time; a longer one through a shadow of its ids (which are there and
/// where each is), made for a country's modifier when the country works it out and forgotten whenever the modifier
/// is changed, cleared, copied over or destroyed, and when the game world changes. Whether a value counts (its
/// definition's DLC is owned) and whether it is kept to 0..100000 is remembered per id. A shadow that is being
/// written, or is not the modifier's own any more, is passed over for the game's own search.
/// </summary>
internal sealed unsafe class ModifierShadow
{
    [Function(CallingConventions.Microsoft)] internal delegate nint ValueFn(nint modifier, nint result, uint id);
    [Function(CallingConventions.Microsoft)] internal delegate void ModifierFn(nint modifier);
    [Function(CallingConventions.Microsoft)] internal delegate void SingleFn(nint modifier, nint pair, long scale);
    [Function(CallingConventions.Microsoft)] internal delegate nint CopyFn(nint destination, nint source, int depth, byte keepDepth, long positive, long negative);
    [Function(CallingConventions.Microsoft)] internal delegate void CountryFn(nint country);

    /// <summary>A modifier: a pointer to its entries, then its room and its size (the int at +0xC).</summary>
    internal const int Size = 0x0C, EntrySize = 16;

    /// <summary>The game's CModifier::GetValue (modifier, out, id) -> out, hooked.</summary>
    internal static delegate* unmanaged<nint, nint, uint, nint> GameGetValue;
    /// <summary>A country's modifier within the country, read from the code that works it out.</summary>
    internal static int ModifierOfCountry { get; private set; }
    /// <summary>The shadows, and the remembered definitions; there once the part is installed.</summary>
    internal static ShadowTable Table = null!;
    internal static DefinitionFlags Definitions = null!;

    private static JitLayout _game = null!;
    private static nint _world, _countries;
    private IHook<SingleFn>? _add;
    private IHook<ModifierFn>? _clear, _destroy;
    private IHook<CopyFn>? _copy;
    private IHook<CountryFn>? _calculate;
    private IHook<ValueFn>? _value;

    /// <summary>
    /// The value of an id in a modifier as CModifier::GetValue gives it, without going through the hook: what other
    /// parts use in place of the game's function. The game is asked only when the definitions cannot say.
    /// </summary>
    internal static long Of(nint modifier, uint id)
    {
        if (Table.Lookup((byte*)modifier, id, Definitions, out var value)) return value;
        var result = GameGetValue(modifier, (nint)(&value), id);
        return *(long*)result;
    }

    /// <summary>
    /// Installs the shadow. It takes the compiled triggers' layout for the game state (it watches the game world from
    /// the frames), so it is installed after them.
    /// </summary>
    internal void Install(Logger log, Frames frames)
    {
        Part.Try(log, "the game's layout for the modifier's shadow", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the modifier's shadow", () =>
        {
            var value = Sig.Find(Signatures.ModifierGetValue);
            var calculate = Sig.Find(Signatures.CountryCalcModifier);
            var clear = Sig.Find(Signatures.ModifierClear);
            var (database, dlc) = Slots(Image.Game, value);
            ModifierOfCountry = ModifierAt(calculate, value, clear);
            Table = new ShadowTable();
            Definitions = new DefinitionFlags { Database = (byte*)database, Dlc = (byte*)dlc };
            // What changes a modifier forgets its shadow first, then what makes one, then what reads one.
            _add = Patches.Hook<SingleFn>(Sig.Find(Signatures.ModifierAddSingle), Add);
            _clear = Patches.Hook<ModifierFn>(clear, Clear);
            _destroy = Patches.Hook<ModifierFn>(Sig.Find(Signatures.ModifierDestructor), Destroy);
            _copy = Patches.Hook<CopyFn>(Sig.Find(Signatures.ModifierCopyScaled), Copy);
            _calculate = Patches.Hook<CountryFn>(calculate, Calculate);
            _value = Patches.Hook<ValueFn>(value, Value);
            GameGetValue = (delegate* unmanaged<nint, nint, uint, nint>)value;
            frames.Watched += Poll;
        });
    }

    /// <summary>
    /// The two slots CModifier::GetValue reads in its first 0x110 bytes: the definitions' database (mov rcx,[rip+disp])
    /// and the owned DLC's function (mov rax,[rip+disp]), the first of each. Throws when either is not in the game's data.
    /// </summary>
    internal static (nint Database, nint Dlc) Slots(Image image, nint value)
    {
        var begin = image.Function(value).Begin;
        nint database = 0, dlc = 0;
        for (var at = begin; at + 7 <= begin + 0x110 && (database == 0 || dlc == 0); at++)
        {
            var code = (byte*)at;
            if (code[0] != 0x48 || code[1] != 0x8B || code[2] != 0x0D && code[2] != 0x05) continue;
            var slot = at + 7 + *(int*)(code + 3);
            if (!image.InData(slot, 8)) continue;
            if (code[2] == 0x0D) database = slot;
            else dlc = slot;
        }
        if (database == 0 || dlc == 0 || database == dlc) throw new InvalidOperationException("the modifier's value is not read from a definitions' database and an owned DLC's function");
        return (database, dlc);
    }

    /// <summary>
    /// Where in a country its modifier is, from the code that works it out: lea r15,[country+offset] before the
    /// modifier is asked for a value and then cleared (mov rcx,r15; call). Throws when the calls are not there.
    /// </summary>
    internal static int ModifierAt(nint calculate, nint value, nint clear)
    {
        var code = (byte*)calculate;
        var offset = 0;
        for (var i = 0; i + 13 <= 0x80; i++)
        {
            if (code[i] == 0x4D && code[i + 1] == 0x8D && code[i + 2] == 0xBE) offset = *(int*)(code + i + 3);
            if (code[i] != 0xE8 || calculate + i + 5 + *(int*)(code + i + 1) != value) continue;
            if (offset <= 0 || offset > 0x4000 || code[i + 5] != 0x49 || code[i + 6] != 0x8B || code[i + 7] != 0xCF || code[i + 8] != 0xE8 ||
                calculate + i + 13 + *(int*)(code + i + 9) != clear)
                throw new InvalidOperationException("the country's working-out does not clear the modifier it asks for a value");
            return offset;
        }
        throw new InvalidOperationException("the country's working-out does not ask its modifier for a value");
    }

    private static void Enter(ref int held)
    {
        while (Interlocked.CompareExchange(ref held, 1, 0) != 0)
            while (Volatile.Read(ref held) != 0) Thread.SpinWait(8);
    }

    private static void Leave(ref int held) => Volatile.Write(ref held, 0);

    /// <summary>
    /// Notes which game world is loaded, on every frame and tick: when another one is, or its countries move, no
    /// shadow and no remembered definition is used again.
    /// </summary>
    internal static void Poll()
    {
        var state = _game.GameState != 0 ? *(nint*)_game.GameState : 0;
        var countries = state != 0 ? *(nint*)(state + _game.Countries) : 0;
        if (state == _world && countries == _countries) return;
        _world = state;
        _countries = countries;
        Table.Forget();
        Definitions.Forget();
    }

    private void Add(nint modifier, nint pair, long scale)
    {
        Table.Invalidate(modifier);
        _add!.OriginalFunction(modifier, pair, scale);
    }

    private void Clear(nint modifier)
    {
        Table.Invalidate(modifier);
        _clear!.OriginalFunction(modifier);
    }

    private void Destroy(nint modifier)
    {
        Table.Invalidate(modifier);
        _destroy!.OriginalFunction(modifier);
    }

    private nint Copy(nint destination, nint source, int depth, byte keepDepth, long positive, long negative)
    {
        Table.Invalidate(destination);
        return _copy!.OriginalFunction(destination, source, depth, keepDepth, positive, negative);
    }

    private void Calculate(nint country)
    {
        if (country == 0)
        {
            _calculate!.OriginalFunction(country);
            return;
        }
        Table.Invalidate(country + ModifierOfCountry);
        _calculate!.OriginalFunction(country);
        Table.Publish(country + ModifierOfCountry);
    }

    private nint Value(nint modifier, nint result, uint id)
    {
        if (modifier == 0 || result == 0 || !Table.Lookup((byte*)modifier, id, Definitions, out var value))
            return _value!.OriginalFunction(modifier, result, id);
        *(long*)result = value;
        return result;
    }

    /// <summary>
    /// What a modifier's definition says about its value, remembered per id (up to 8192): whether the value counts (the
    /// definition's DLC is owned: the function behind a slot gives the owned ones, and with no function none is) and
    /// whether it is kept to 0..100000. All of it is forgotten when the database or the owned ones are not what they
    /// were when it was remembered.
    /// </summary>
    internal sealed unsafe class DefinitionFlags
    {
        internal const int Most = 8192;
        /// <summary>A definition: 0x78 bytes, its flags at +0x60 (bit 4 keeps the value to 0..100000) and the DLC it needs at +0x68.</summary>
        internal const int DefinitionSize = 0x78, Flagged = 0x60, Needed = 0x68;
        private const byte Filled = 0x80, Counts = 0x01, Kept = 0x02, NeedsDlc = 0x04;

        /// <summary>The game's slots: the definitions' database (a pointer to it) and the owned DLC's function (a pointer to it), both read by GetValue.</summary>
        internal byte* Database, Dlc;
        private readonly byte[] _flags = new byte[Most];
        private nint _database;
        private uint _owned;
        private int _lock;

        /// <summary>Forgets everything remembered.</summary>
        internal void Forget()
        {
            Enter(ref _lock);
            Array.Clear(_flags);
            Volatile.Write(ref _owned, 0xFFFFFFFFu);
            Volatile.Write(ref _database, 0);
            Leave(ref _lock);
        }

        /// <summary>What is remembered for the id: 0 when nothing is (or the id is above what is remembered).</summary>
        internal byte Flag(uint id) => id < Most ? Volatile.Read(ref _flags[id]) : (byte)0;

        /// <summary>
        /// Whether what was remembered for the id still holds: the database is the same and the flag was not
        /// forgotten meanwhile, and for a value that needs a DLC the owned ones too.
        /// </summary>
        internal bool Fresh(uint id, byte flag)
        {
            if (Database != null && (*(nint*)Database != Volatile.Read(ref _database) || Volatile.Read(ref _flags[id]) != flag)) return false;
            if ((flag & NeedsDlc) != 0 && Dlc != null && (Ask() != Volatile.Read(ref _owned) || Volatile.Read(ref _flags[id]) != flag)) return false;
            return true;
        }

        /// <summary>The value of an entry as the definition says: 0 when its DLC is not owned, kept to 0..100000 when it says so; false without a database, and nothing written then.</summary>
        internal bool Apply(uint id, long raw, out long value)
        {
            if (id < Most)
            {
                var flag = Volatile.Read(ref _flags[id]);
                if ((flag & Filled) != 0 && Fresh(id, flag))
                {
                    value = Finish(flag, raw);
                    return true;
                }
            }
            var database = Database != null ? *(nint*)Database : 0;
            if (database == 0)
            {
                value = 0;
                return false;
            }
            Read(id, database, raw, out value);
            return true;
        }

        /// <summary>Whether a value of the id counts at all (its DLC is owned): with no database every one does.</summary>
        internal bool Allowed(uint id)
        {
            if (id < Most)
            {
                var flag = Volatile.Read(ref _flags[id]);
                if ((flag & Filled) != 0 && Fresh(id, flag)) return (flag & Counts) != 0;
            }
            var database = Database != null ? *(nint*)Database : 0;
            return database == 0 || Read(id, database, 0, out _);
        }

        private static long Finish(byte flag, long raw) => (flag & Counts) == 0 ? 0 : (flag & Kept) != 0 ? Math.Clamp(raw, 0, 100000L) : raw;

        /// <summary>The DLC the function behind the slot says are owned (none when there is no function).</summary>
        private uint Ask()
        {
            var function = Dlc != null ? *(nint*)Dlc : 0;
            return function != 0 ? ((delegate* unmanaged<uint>)function)() : 0u;
        }

        /// <summary>
        /// The definition's answer for the id: read, and remembered under the database and the owned ones of the
        /// moment; everything remembered under others is forgotten first. Whether the value counts.
        /// </summary>
        private bool Read(uint id, nint database, long raw, out long value)
        {
            var owned = Ask();
            if (Volatile.Read(ref _database) != database || Volatile.Read(ref _owned) != owned)
            {
                Enter(ref _lock);
                if (Volatile.Read(ref _database) != database || Volatile.Read(ref _owned) != owned)
                {
                    Array.Clear(_flags);
                    Volatile.Write(ref _owned, owned);
                    Volatile.Write(ref _database, database);
                }
                Leave(ref _lock);
            }
            var definition = (byte*)database + id * DefinitionSize;
            var needed = *(uint*)(definition + Needed);
            // As the game has it: a DLC is wanted and the function is not there, none is owned.
            var counts = needed == 0 || (owned & needed) != 0;
            var kept = (*(uint*)(definition + Flagged) >> 4) & 1;
            value = counts ? kept != 0 ? Math.Clamp(raw, 0, 100000L) : raw : 0;
            if (id < Most) Volatile.Write(ref _flags[id], (byte)(Filled | (counts ? Counts : 0) | (kept != 0 ? Kept : 0) | (needed != 0 ? NeedsDlc : 0)));
            return counts;
        }
    }

    /// <summary>
    /// The shadows of 4096 modifiers by their address (four places looked at, a lock per 64 groups of four for the
    /// writers, a sequence counter per shadow that is read again): a shadow says which ids below 8192 the modifier
    /// has (a bit each), where each is (the bits set before it in its word, and in the words before) and that the
    /// ids were sorted, and the entries and size it was made from; it answers only while the modifier still has those.
    /// </summary>
    internal sealed unsafe class ShadowTable : IDisposable
    {
        internal const int MostIds = 8192, MostCount = 65535, Slots = 4096, Probes = 4, Stripes = 64;
        private const int Words = MostIds / 64, Presence = 0x40, Ranks = 0x440, SlotSize = 0x540;

        [StructLayout(LayoutKind.Explicit, Size = SlotSize)]
        private struct Slot
        {
            [FieldOffset(0x00)] public uint Sequence;
            [FieldOffset(0x08)] public nint Key;
            [FieldOffset(0x10)] public uint Valid;
            [FieldOffset(0x14)] public int Count;
            [FieldOffset(0x18)] public nint Entries;
            [FieldOffset(0x28)] public byte Sorted;
        }

        private readonly Slot* _slots = (Slot*)NativeMemory.AlignedAlloc((nuint)(Slots * SlotSize), 64);
        private readonly nint* _keys = (nint*)NativeMemory.AllocZeroed((nuint)(Slots * sizeof(nint)));
        private readonly int[] _locks = new int[Stripes];
        private int _any;

        internal ShadowTable() => NativeMemory.Clear(_slots, (nuint)(Slots * SlotSize));

        public void Dispose()
        {
            NativeMemory.AlignedFree(_slots);
            NativeMemory.Free(_keys);
        }

        /// <summary>(key * the golden ratio's high bits): a group of four places.</summary>
        private static uint Place(nint key) => (uint)(unchecked((ulong)key * 0x9E3779B97F4A7C15UL) >> 48) & (Slots - 1) & ~(uint)(Probes - 1);

        /// <summary>
        /// The value of an id in a modifier, as the hook answers it: a size of 0 or less, no entries, or an id
        /// outside the first and last entry is 0; up to eight entries are looked through four at a time; more through
        /// the shadow, else through the game's own halving. A found value is given by the definitions. False only
        /// when they cannot say (no database): the game is asked then.
        /// </summary>
        internal bool Lookup(byte* modifier, uint id, DefinitionFlags definitions, out long value)
        {
            value = 0;
            var count = *(int*)(modifier + ModifierShadow.Size);
            var entries = *(byte**)modifier;
            if (count <= 0 || entries == null) return true;
            if (id < *(uint*)entries || id > *(uint*)(entries + EntrySize * (count - 1L))) return true;
            if (count <= 8)
            {
                var i = 0;
                for (; i + 4 <= count; i += 4)
                {
                    var found = FirstOfFour(entries + EntrySize * i, id);
                    if (found >= 0) return definitions.Apply(id, *(long*)(entries + EntrySize * (i + found) + 8), out value);
                }
                for (; i < count; i++)
                    if (*(uint*)(entries + EntrySize * i) == id) return definitions.Apply(id, *(long*)(entries + EntrySize * i + 8), out value);
                return true;
            }
            if (Shadow(modifier, id, definitions, out value)) return true;
            // The game's own halving: the middle of what is left is looked at, and taken (with the last of an odd rest) when its id is below the wanted one.
            var at = entries;
            for (var rest = count; rest != 0; rest >>= 1)
                if (*(uint*)(at + EntrySize * (rest >> 1)) < id) at += EntrySize * ((rest >> 1) + (rest & 1));
            return at == entries + EntrySize * count || id < *(uint*)at || definitions.Apply(id, *(long*)(at + 8), out value);
        }

        /// <summary>The first of four entries whose id is the wanted one, or -1: the four ids gathered and compared at once.</summary>
        private static int FirstOfFour(byte* entry, uint id)
        {
            var e0 = Sse2.LoadVector128((int*)entry);
            var e1 = Sse2.LoadVector128((int*)(entry + EntrySize));
            var e2 = Sse2.LoadVector128((int*)(entry + 2 * EntrySize));
            var e3 = Sse2.LoadVector128((int*)(entry + 3 * EntrySize));
            var ids = Sse2.UnpackLow(Sse2.UnpackLow(e0, e1).AsInt64(), Sse2.UnpackLow(e2, e3).AsInt64()).AsInt32();
            var mask = Sse2.MoveMask(Sse2.CompareEqual(ids, Vector128.Create((int)id)).AsByte());
            return mask == 0 ? -1 : BitOperations.TrailingZeroCount(mask) >> 2;
        }

        /// <summary>
        /// The value through the modifier's shadow when it is whole and still the modifier's own (the same entries
        /// and size): 0 for an id it does not have, else the entry at its place. A shadow that is not there, is
        /// being written, was made of ids that were not sorted or no longer names the entry answers nothing.
        /// </summary>
        private bool Shadow(byte* modifier, uint id, DefinitionFlags definitions, out long value)
        {
            value = 0;
            if (id >= MostIds || Volatile.Read(ref _any) == 0) return false;
            var place = Place((nint)modifier);
            for (var p = 0; p < Probes; p++)
            {
                if (Volatile.Read(ref _keys[place + p]) != (nint)modifier) continue;
                var slot = _slots + place + p;
                var before = Volatile.Read(ref slot->Sequence);
                if ((before & 1) != 0) return false;
                var key = slot->Key;
                var valid = slot->Valid;
                var count = slot->Count;
                var entries = slot->Entries;
                var live = *(byte**)modifier;
                if (key != (nint)modifier || valid == 0 || entries != (nint)live || count != *(int*)(modifier + ModifierShadow.Size)) return false;
                var word = ((ulong*)((nint)slot + Presence))[id >> 6];
                var bit = 1UL << (int)(id & 63);
                if ((word & bit) == 0)
                {
                    Interlocked.MemoryBarrier();
                    if (Volatile.Read(ref slot->Sequence) != before) return false;
                    return true;
                }
                var sorted = slot->Sorted;
                var rank = ((ushort*)((nint)slot + Ranks))[id >> 6];
                Interlocked.MemoryBarrier();
                if (Volatile.Read(ref slot->Sequence) != before || sorted == 0) return false;
                var at = rank + BitOperations.PopCount(word & (bit - 1));
                if (at >= (uint)count || *(uint*)(live + EntrySize * at) != id) return false;
                return definitions.Apply(id, *(long*)(live + EntrySize * at + 8), out value);
            }
            return false;
        }

        /// <summary>
        /// Makes the modifier's shadow. One that cannot be made (more than 65535 entries, or none where the size
        /// says there are) is forgotten instead.
        /// </summary>
        internal void Publish(nint modifier)
        {
            if (modifier == 0) return;
            var count = *(int*)(modifier + ModifierShadow.Size);
            var entries = *(byte**)modifier;
            if (count < 0 || count > MostCount || count > 0 && entries == null)
            {
                Invalidate(modifier);
                return;
            }
            Span<ulong> words = stackalloc ulong[Words];
            Span<ushort> ranks = stackalloc ushort[Words];
            words.Clear();
            byte sorted = 1;
            if (count > 0)
            {
                var low = 0;
                uint previous = 0;
                for (var i = 0; i < count; i++)
                {
                    var id = *(uint*)(entries + EntrySize * i);
                    if (i > 0 && id <= previous) sorted = 0;
                    previous = id;
                    if (id < MostIds)
                    {
                        words[(int)(id >> 6)] |= 1UL << (int)(id & 63);
                        low++;
                    }
                }
                if (sorted != 0)
                {
                    // The place of each word's first id: all the ids in the words before it. Were ids skipped (not sorted), the ranks would not name the entries.
                    var before = 0;
                    for (var w = 0; w < Words; w++)
                    {
                        ranks[w] = (ushort)before;
                        before += BitOperations.PopCount(words[w]);
                    }
                    if (before != low) sorted = 0;
                }
            }

            var place = Place(modifier);
            var stripe = (int)(place >> 2) & (Stripes - 1);
            Enter(ref _locks[stripe]);
            var chosen = place;
            var free = -1;
            for (var p = 0; p < Probes; p++)
            {
                var key = Volatile.Read(ref _keys[place + p]);
                if (key == modifier)
                {
                    chosen = place + (uint)p;
                    free = -2;
                    break;
                }
                if (free < 0 && (key == 0 || _slots[place + p].Valid == 0)) free = (int)(place + p);
            }
            if (free >= 0) chosen = (uint)free;
            var slot = _slots + chosen;
            var sequence = slot->Sequence;
            Volatile.Write(ref slot->Sequence, sequence + 1);
            Interlocked.MemoryBarrier();
            slot->Key = modifier;
            slot->Valid = 1;
            slot->Count = count;
            slot->Entries = (nint)entries;
            slot->Sorted = sorted;
            var presence = (ulong*)((nint)slot + Presence);
            var prefix = (ushort*)((nint)slot + Ranks);
            for (var w = 0; w < Words; w++)
            {
                presence[w] = words[w];
                prefix[w] = ranks[w];
            }
            Volatile.Write(ref slot->Sequence, sequence + 2);
            Volatile.Write(ref _keys[chosen], modifier);
            Volatile.Write(ref _any, 1);
            Leave(ref _locks[stripe]);
        }

        /// <summary>Forgets the modifier's shadow, when it has one.</summary>
        internal void Invalidate(nint modifier)
        {
            if (modifier == 0 || Volatile.Read(ref _any) == 0) return;
            var place = Place(modifier);
            var there = false;
            for (var p = 0; p < Probes; p++) there |= Volatile.Read(ref _keys[place + p]) == modifier;
            if (!there) return;
            var stripe = (int)(place >> 2) & (Stripes - 1);
            Enter(ref _locks[stripe]);
            for (var p = 0; p < Probes; p++)
            {
                if (Volatile.Read(ref _keys[place + p]) != modifier) continue;
                var slot = _slots + place + p;
                var sequence = slot->Sequence;
                Volatile.Write(ref slot->Sequence, sequence + 1);
                Interlocked.MemoryBarrier();
                slot->Valid = 0;
                slot->Entries = 0;
                slot->Count = 0;
                Volatile.Write(ref slot->Sequence, sequence + 2);
            }
            Leave(ref _locks[stripe]);
        }

        /// <summary>Forgets every shadow: no modifier's address can be trusted after the game world changed.</summary>
        internal void Forget()
        {
            for (var s = 0; s < Stripes; s++) Enter(ref _locks[s]);
            for (var i = 0; i < Slots; i++)
            {
                var slot = _slots + i;
                var sequence = slot->Sequence;
                Volatile.Write(ref slot->Sequence, sequence + 1);
                Interlocked.MemoryBarrier();
                Volatile.Write(ref _keys[i], 0);
                slot->Key = 0;
                slot->Valid = 0;
                slot->Entries = 0;
                slot->Count = 0;
                Volatile.Write(ref slot->Sequence, sequence + 2);
            }
            Volatile.Write(ref _any, 0);
            for (var s = Stripes - 1; s >= 0; s--) Leave(ref _locks[s]);
        }
    }
}
