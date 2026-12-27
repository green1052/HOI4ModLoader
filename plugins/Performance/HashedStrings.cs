using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A hashed string is looked up in a table of them (its keys are 40 bytes each: their characters at 0 or behind a
/// pointer when their capacity at +0x18 is above 15, and their hash at +0x20) by walking the keys for the first with
/// the hash and the same text, capital letters aside. A thread that asks about a table of 16 or more keys keeps an
/// index of it: each text's first key, found through its hash. The thread has eight places, for the tables it asked
/// about most recently, and uses one again while the table is the same and still shows five of the hashes it was
/// built from; a longer table is added to, and a changed one is made over. When the game world changes, no index
/// is used again. Small tables are walked as the game does.
/// </summary>
internal sealed unsafe class HashedStrings
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint values, nint needle, nint keys);

    internal const int Stride = 40, Least = 16, Places = 8;
    private const int Capacity = 0x08, Count = 0x0C, Room = 0x18;
    internal const int Hash = 0x20;

    private static JitLayout _game = null!;
    private static long _epoch = 2;
    private static nint _world, _countries, _tags;
    [ThreadStatic] private static Lookup? _thread;

    private readonly List<IHook<FindFn>> _hooks = [];

    /// <summary>Installs the index. It reads the same layout of the game as the compiled triggers, so it comes after them.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the hashed strings", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the hashed strings' index", () =>
        {
            foreach (var at in Sig.FindAll(Signatures.HashedStringFind, 23)) _hooks.Add(Patches.Hook<FindFn>(at, Find));
        });
    }

    private nint Find(nint values, nint needle, nint keys)
    {
        var entries = *(nint**)values;
        var count = *(int*)(keys + Count);
        if (count <= 0) return entries[0];
        var text = Text((byte*)needle);
        var found = (_thread ??= new Lookup()).First(*(byte**)keys, count, *(int*)(keys + Capacity), *(uint*)(needle + Hash), text, (ulong)Volatile.Read(ref _epoch));
        return found >= 0 ? entries[found + 1] : entries[0];
    }

    /// <summary>
    /// Notes which game world is loaded, on every frame and tick: when another one is, or its countries or its tag
    /// table move, no index is used again.
    /// </summary>
    internal static void Poll()
    {
        if (_game == null) return;
        var state = _game.GameState != 0 ? *(nint*)_game.GameState : 0;
        var countries = state != 0 ? *(nint*)(state + _game.Countries) : 0;
        var tags = state != 0 ? *(nint*)(state + _game.TagToIndex) : 0;
        if (state == _world && countries == _countries && tags == _tags) return;
        _world = state;
        _countries = countries;
        _tags = tags;
        WorldChanged();
    }

    /// <summary>Moves the time on by two: an index is used again only at the time it was made at.</summary>
    internal static void WorldChanged() => Interlocked.Add(ref _epoch, 2);

    /// <summary>The characters of a key: behind a pointer when its capacity is above 15, else in the key itself.</summary>
    internal static byte* Text(byte* key) => *(ulong*)(key + Room) > 15 ? *(byte**)key : key;

    /// <summary>Whether a key has the hash and the text, capital letters aside, up to its end.</summary>
    internal static bool Same(byte* key, uint hash, byte* text)
    {
        if (*(uint*)(key + Hash) != hash) return false;
        var a = Text(key);
        if (a == text) return true;
        if (a == null || text == null) return false;
        for (var i = 0; ; i++)
        {
            uint x = a[i], y = text[i];
            if (x != y)
            {
                if (x - 65 <= 25u) x += 32; // only A to Z fold, as an unsigned compare: everything below A stays
                if (y - 65 <= 25u) y += 32;
                if (x != y) return false;
            }
            if (x == 0) return true;
        }
    }

    /// <summary>The game's own walk: the first key with the hash and the text, or -1.</summary>
    internal static int Walk(byte* keys, int count, uint hash, byte* text)
    {
        for (var i = 0; i < count; i++)
            if (Same(keys + i * Stride, hash, text)) return i;
        return -1;
    }

    /// <summary>Where a hash goes in a table: its place is spread over the table's places.</summary>
    internal static uint Spread(uint hash) => unchecked(hash * 0x9E3779B1u) ^ (hash >> 16);

    /// <summary>The places a table for <paramref name="keys"/> keys has: a power of two from 32 up to 2^26, twice the keys at the least.</summary>
    internal static int PlacesFor(int keys)
    {
        var places = 32;
        while (places < keys * 2 && places < 1 << 26) places <<= 1;
        return places;
    }

    /// <summary>A thread's places: an index for each of the key arrays it asked about most recently.</summary>
    internal sealed class Lookup
    {
        private readonly Place[] _places = [.. Enumerable.Range(0, Places).Select(_ => new Place())];
        private ulong _tick;

        /// <summary>The first key with the hash and the text among <paramref name="count"/> keys at <paramref name="keys"/>: through the index where it can be used, by the game's walk otherwise.</summary>
        internal int First(byte* keys, int count, int capacity, uint hash, byte* text, ulong epoch)
        {
            if (count < Least) return Walk(keys, count, hash, text);
            var place = PlaceFor(keys);
            place.Tick = ++_tick;
            // The index is of this array as it is now: the same array and capacity, made at this time, not shorter than when it was made, and still showing its five hashes.
            var usable = place.Table != null && place.Keys == keys && place.Epoch == epoch && place.Capacity == capacity && place.Indexed > 0 && count >= place.Indexed && place.Shows(keys);
            if (!usable)
            {
                if (!place.Make(keys, count, capacity, epoch)) return Walk(keys, count, hash, text);
            }
            else if (count > place.Indexed && !place.Extend(keys, count) && !place.Make(keys, count, capacity, epoch)) return Walk(keys, count, hash, text);

            uint at = Spread(hash) & place.Mask;
            for (;;)
            {
                var slot = place.Table![at];
                if (slot.Index == 0)
                {
                    // Not there: the walk decides, and an index that lacks a key is made over.
                    var found = Walk(keys, count, hash, text);
                    if (found >= 0) place.Make(keys, count, capacity, epoch);
                    return found;
                }
                var index = slot.Index - 1;
                var key = keys + index * Stride;
                // A key the index names is no longer the one it was made from: the array changed under it.
                if (index >= count || *(uint*)(key + Hash) != slot.Hash)
                {
                    place.Make(keys, count, capacity, epoch);
                    return Walk(keys, count, hash, text);
                }
                if (slot.Hash == hash && Same(key, hash, text)) return index;
                at = (at + 1) & place.Mask;
            }
        }

        /// <summary>The place holding the keys, or the one asked about longest ago.</summary>
        private Place PlaceFor(byte* keys)
        {
            var oldest = _places[0];
            foreach (var place in _places)
            {
                if (place.Keys == keys) return place;
                if (place.Tick < oldest.Tick) oldest = place;
            }
            return oldest;
        }
    }

    private struct Slot
    {
        internal uint Hash;
        internal int Index;
    }

    /// <summary>One key array's index: of each text its first key, by hash, with five of the array's hashes to show it is still that array.</summary>
    private sealed class Place
    {
        private readonly uint[] _shown = new uint[5];
        internal byte* Keys;
        internal Slot[]? Table;
        internal int Indexed, Capacity, Size, Buffer;
        internal uint Mask;
        internal ulong Epoch, Tick;

        /// <summary>Whether the array still shows the five hashes it was indexed for: its first, last and three between.</summary>
        internal bool Shows(byte* keys)
        {
            var n = Indexed;
            return _shown[0] == *(uint*)(keys + Hash) && _shown[1] == *(uint*)(keys + (n >> 2) * Stride + Hash) && _shown[2] == *(uint*)(keys + (n >> 1) * Stride + Hash)
                && _shown[3] == *(uint*)(keys + (n * 3 >> 2) * Stride + Hash) && _shown[4] == *(uint*)(keys + (n - 1) * Stride + Hash);
        }

        /// <summary>Makes the index over all the keys; false when the array is too large to be indexed.</summary>
        internal bool Make(byte* keys, int count, int capacity, ulong epoch)
        {
            if (count > 1 << 24) return false;
            var size = PlacesFor(count);
            if (size < count * 2) return false;
            if (size > Buffer) Table = new Slot[Buffer = size];
            else Array.Clear(Table!, 0, size);
            Keys = keys;
            Capacity = capacity;
            Size = size;
            Mask = (uint)size - 1;
            Indexed = count;
            Epoch = epoch;
            Remember(keys, count);
            for (var i = 0; i < count; i++) Put(keys, i);
            return true;
        }

        /// <summary>Notes five of the array''s hashes: its first, last and three between, as they are now.</summary>
        private void Remember(byte* keys, int count)
        {
            _shown[0] = *(uint*)(keys + Hash);
            _shown[1] = *(uint*)(keys + (count >> 2) * Stride + Hash);
            _shown[2] = *(uint*)(keys + (count >> 1) * Stride + Hash);
            _shown[3] = *(uint*)(keys + (count * 3 >> 2) * Stride + Hash);
            _shown[4] = *(uint*)(keys + (count - 1) * Stride + Hash);
        }

        /// <summary>Adds the keys the array gained since it was indexed; false when the table is too full for them.</summary>
        internal bool Extend(byte* keys, int count)
        {
            if (count * 2 > Size) return false;
            for (var i = Indexed; i < count; i++) Put(keys, i);
            Indexed = count;
            Remember(keys, count);
            return true;
        }

        /// <summary>Puts a key in its hash's place, unless an earlier key with the hash and the text is there already.</summary>
        private void Put(byte* keys, int index)
        {
            var key = keys + index * Stride;
            var hash = *(uint*)(key + Hash);
            var text = Text(key);
            uint at = Spread(hash) & Mask;
            for (;;)
            {
                var slot = Table![at];
                if (slot.Index == 0)
                {
                    Table[at] = new Slot { Hash = hash, Index = index + 1 };
                    return;
                }
                if (slot.Hash == hash && Same(keys + (slot.Index - 1) * Stride, hash, text)) return;
                at = (at + 1) & Mask;
            }
        }
    }
}
