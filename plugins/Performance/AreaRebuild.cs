using System.Runtime.Intrinsics;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The theatre manager's areas (CArea) at a peace conference: a province is looked for in the area's list two at a
/// time before it is added; the new areas' entries are matched to the existing ones through an index of their first
/// 16 bytes instead of every entry against every area; and whether two lists of 16-byte pairs share one is answered
/// through such an index too. What the hooks call and read is taken from the game's code.
/// </summary>
internal sealed unsafe class AreaRebuild
{
    [Function(CallingConventions.Microsoft)] internal delegate void AddProvinceFn(nint area, nint province);
    [Function(CallingConventions.Microsoft)] internal delegate void MatchFn(nint existing, nint manager, nint entries);
    [Function(CallingConventions.Microsoft)] internal delegate byte CommonFn(nint first, nint second);

    private IHook<AddProvinceFn>? _add;
    private IHook<MatchFn>? _match;
    private IHook<CommonFn>? _common;
    private static delegate* unmanaged<nint, nint, nint> _register, _alternative;
    private static delegate* unmanaged<nint, nint*, nint> _push;
    private static byte* _guard, _flag;

    // AddProvince's code: mov rdx,rbx; mov rcx,r10; call (the province is registered with the area), lea rdx,[rsp+38h];
    // lea rcx,[rbx+20h]; call (the province pushed), mov byte [rbx+7Dh],1, cmp byte [rip+..],0; je; mov byte [rip+..],1.
    private static readonly byte[] Register = [0x48, 0x8B, 0xD3, 0x49, 0x8B, 0xCA, 0xE8], Push = [0x48, 0x8D, 0x54, 0x24, 0x38, 0x48, 0x8D, 0x4B, 0x20, 0xE8];
    private static readonly byte[] Dirty = [0xC6, 0x43, 0x7D, 0x01], Guard = [0x80, 0x3D], Skip = [0x74, 0x07], Set = [0xC6, 0x05];
    // The matching's inner loop over the new entries, and the call after it (mov rdx,r12; mov rcx,r8; call) that
    // resolves an area's key another way.
    private static readonly byte[] Inner = [0x4C, 0x39, 0x00, 0x75, 0x07, 0x48, 0x83, 0x78, 0x08, 0x00, 0x74, 0x12, 0xFF, 0xC2, 0x48, 0xFF, 0xC1, 0x48, 0x05, 0xC0, 0x00, 0x00, 0x00];

    /// <summary>Installs the three, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the areas' province", () =>
        {
            var at = Sig.Find(Signatures.AreaAddProvince);
            var (register, push, guard, flag) = ReadProvince(at);
            _register = (delegate* unmanaged<nint, nint, nint>)register;
            _push = (delegate* unmanaged<nint, nint*, nint>)push;
            _guard = (byte*)guard;
            _flag = (byte*)flag;
            _add = Patches.Hook<AddProvinceFn>(at, AddProvince);
        });
        Part.Try(log, "the areas' entry matching", () =>
        {
            var at = Sig.Find(Signatures.AreaMatchEntries);
            _alternative = (delegate* unmanaged<nint, nint, nint>)ReadAlternative(at);
            _match = Patches.Hook<MatchFn>(at, Match);
        });
        Part.Try(log, "the areas' common pairs", () =>
        {
            var at = Sig.Find(Signatures.AreaCommonPairs);
            _common = Patches.Hook<CommonFn>(at, Common);
        });
    }

    /// <summary>
    /// What CArea::AddProvince at <paramref name="at"/> calls and reads: the province's registration with the area
    /// and the list's push, then right after the area is marked changed the guard compared with 0 (skipped over when
    /// off) and the flag set through it.
    /// </summary>
    internal static (nint Register, nint Push, nint Guard, nint Flag) ReadProvince(nint at)
    {
        var register = Callee(After(at, Register));
        var push = Callee(After(at, Push));
        var guardAt = After(at, Dirty);
        Expect(guardAt, Guard, "the area's change is not guarded by a byte");
        Expect(guardAt + Guard.Length + 5, Skip, "the area's guard is not skipped over when it is off");
        var flagAt = guardAt + Guard.Length + 5 + Skip.Length;
        Expect(flagAt, Set, "the area's change does not set a flag through a guard");
        return (register, push, guardAt + 5 + *(int*)(guardAt + Guard.Length), flagAt + 5 + *(int*)(flagAt + Set.Length));
    }

    /// <summary>The function the matching at <paramref name="at"/> resolves an area's key with: the call is the inner loop's forty-first byte.</summary>
    internal static nint ReadAlternative(nint at) => Callee(After(at, Inner) + 19);

    private static void AddProvince(nint area, nint province)
    {
        if (area == 0) return;
        if (Holds(*(nint**)(area + 0x20), *(int*)(area + 0x2C), province)) return;
        _register(province, area);
        // The game pushes a copy of the pointer from the stack.
        var copy = province;
        _push(area + 0x20, &copy);
        *(byte*)(area + 0x7D) = 1;
        if (*_guard != 0) *_flag = 1;
    }

    [ThreadStatic] private static bool _matching;
    [ThreadStatic] private static PairIndex? _entries;
    [ThreadStatic] private static List<int>? _remove;

    private void Match(nint existing, nint manager, nint entries)
    {
        if (!MatchEntries(existing, manager, entries, _alternative)) _match!.OriginalFunction(existing, manager, entries);
    }

    /// <summary>
    /// The game's matching of new areas' entries (0xC0 bytes each, their first 16 the key, the area's place at 0x10)
    /// to the existing areas (their key the qword at 0x70): each area's key is looked up among the entries, else the
    /// key resolved by <paramref name="alternative"/>; an entry with an area already makes the area a duplicate, which
    /// goes (the last first, destroyed through its vtable) and otherwise takes the entry. Whether it was done here:
    /// not without entries or areas to speak of (16 at least), or while the thread is matching already.
    /// </summary>
    internal static bool MatchEntries(nint existing, nint manager, nint entries, delegate* unmanaged<nint, nint, nint> alternative)
    {
        if (existing == 0 || entries == 0) return false;
        var areas = *(int*)(existing + 0x0C);
        if (areas <= 0) return true;
        var fresh = *(int*)(entries + 0x0C);
        // Few new entries: the game's own matching is short enough.
        if (fresh < 16) return false;
        var newData = *(byte**)entries;
        var areasData = *(nint**)existing;
        if (newData == null || areasData == null || _matching) return false;
        var index = _entries ??= new PairIndex();
        if (!index.Reset(fresh)) return false;
        var remove = _remove ??= [];
        remove.Clear();
        _matching = true;
        try
        {
            // Every new entry by its first 16 bytes: the first of entries that share them.
            for (var j = 0; j < fresh; j++)
            {
                var (k0, k1) = Pair(newData + 0xC0 * j);
                index.InsertFirst(k0, k1, j);
            }
            for (var i = 0; i < areas; i++)
            {
                var area = areasData[i];
                if (area == 0) continue;
                var key = *(ulong*)(area + 0x70);
                var found = index.Find(key, 0);
                if (found < 0)
                {
                    var other = alternative((nint)key, manager);
                    if (other != 0) found = index.Find(0, (ulong)other);
                }
                if (found < 0) continue;
                var slot = (nint*)(newData + 0xC0 * found + 0x10);
                // An entry taken by an area already: this area is a duplicate and goes; otherwise it is the entry's.
                if (*slot != 0) remove.Add(i);
                else *slot = area;
            }
            // The duplicates go, the last first, each destroyed as the game destroys it.
            for (var k = remove.Count - 1; k >= 0; k--)
            {
                var at = remove[k];
                var data = *(nint**)existing;
                var size = *(int*)(existing + 0x0C);
                if (data == null || size <= 0 || at < 0 || at >= size) continue;
                var dead = data[at];
                data[at] = data[size - 1];
                *(int*)(existing + 0x0C) = size - 1;
                if (dead != 0) ((delegate* unmanaged<nint, int, void>)(*(nint**)dead)[0])(dead, 1);
            }
        }
        finally { _matching = false; }
        return true;
    }

    private static byte Common(nint first, nint second) =>
        CommonPair(*(byte**)(first + 0x48), *(int*)(first + 0x54), *(byte**)second, *(int*)(second + 0x0C)) ? (byte)1 : (byte)0;

    /// <summary>Where <paramref name="opcode"/> first is in the 0x260 bytes at <paramref name="from"/>: right after it.</summary>
    private static nint After(nint from, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, 0x260);
        for (var i = 0; i + opcode.Length <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length;
        throw new InvalidOperationException($"the area's code does not contain {Convert.ToHexString(opcode)}");
    }

    /// <summary>The function called by the <c>call rel32</c> whose displacement is at <paramref name="at"/>.</summary>
    private static nint Callee(nint at) => at + 4 + *(int*)at;

    private static void Expect(nint at, byte[] opcode, string what)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode)) throw new InvalidOperationException(what);
    }

    /// <summary>
    /// A thread's index of 16-byte pairs: open addressing in a power of two of slots, at least 64 and more than twice
    /// the entries. An empty slot has another generation than the index's; a pair met again keeps its first place.
    /// </summary>
    internal sealed class PairIndex
    {
        private ulong[] _k0 = [], _k1 = [];
        private int[] _value = [];
        private uint[] _stamp = [];
        private uint _mask, _generation;

        /// <summary>Empties the index for <paramref name="entries"/> entries: false when they are more than it can hold.</summary>
        internal bool Reset(int entries)
        {
            uint need = 64;
            var target = (ulong)entries * 2 + 8;
            while (need < 131072 && need < target) need <<= 1;
            if (need < target) return false;
            if (_k0.Length >= need)
            {
                _mask = (uint)_k0.Length - 1;
                // The generations start over when the one runs out.
                if (++_generation == 0)
                {
                    Array.Clear(_stamp);
                    _generation = 1;
                }
                return true;
            }
            _k0 = new ulong[need];
            _k1 = new ulong[need];
            _value = new int[need];
            _stamp = new uint[need];
            _mask = need - 1;
            _generation = 1;
            return true;
        }

        /// <summary>Puts the pair's place, unless a pair like it is in already: false when the index is full.</summary>
        internal bool InsertFirst(ulong k0, ulong k1, int value)
        {
            if (_k0.Length == 0 || _generation == 0) return false;
            var at = Hash(k0, k1) & _mask;
            for (var probe = 0u; probe <= _mask; probe++, at = (at + 1) & _mask)
            {
                if (_stamp[at] != _generation)
                {
                    _k0[at] = k0;
                    _k1[at] = k1;
                    _value[at] = value;
                    _stamp[at] = _generation;
                    return true;
                }
                if (_k0[at] == k0 && _k1[at] == k1) return true;
            }
            return false;
        }

        /// <summary>The place put for the pair, or -1 when it is not in.</summary>
        internal int Find(ulong k0, ulong k1)
        {
            if (_k0.Length == 0 || _generation == 0) return -1;
            var at = Hash(k0, k1) & _mask;
            for (var probe = 0u; probe <= _mask; probe++, at = (at + 1) & _mask)
            {
                if (_stamp[at] != _generation) return -1;
                if (_k0[at] == k0 && _k1[at] == k1) return _value[at];
            }
            return -1;
        }

        private static uint Hash(ulong k0, ulong k1)
        {
            var h = unchecked(k0 * 0x9E3779B97F4A7C15) ^ unchecked(k1 * 0xBF58476D1CE4E5B9);
            h ^= h >> 30;
            h *= 0xBF58476D1CE4E5B9;
            h ^= h >> 27;
            return (uint)(h ^ (h >> 32));
        }
    }

    [ThreadStatic] private static PairIndex? _pairs;

    /// <summary>Whether province <paramref name="province"/> is among the area's <paramref name="count"/> provinces: two at a time.</summary>
    internal static bool Holds(nint* provinces, int count, nint province)
    {
        if (provinces == null || count <= 0) return false;
        var wanted = Vector128.Create((long)province);
        var i = 0;
        for (; i + 1 < count; i += 2)
            // Two pointers at a time: one lane matching is a find.
            if (Vector128.Equals(Vector128.LoadUnsafe(ref *(long*)(provinces + i)), wanted).ExtractMostSignificantBits() != 0) return true;
        return i < count && provinces[i] == province;
    }

    /// <summary>
    /// Whether the <paramref name="a"/> pairs at <paramref name="first"/> and the <paramref name="b"/> pairs at
    /// <paramref name="second"/> share one: the shorter list goes into the thread's index when both are long, and every
    /// one of the longer is looked up; otherwise every pair is compared with every one.
    /// </summary>
    internal static bool CommonPair(byte* first, int a, byte* second, int b)
    {
        if (first == null || second == null || a <= 0 || b <= 0) return false;
        if (a >= 16 && b >= 16)
        {
            // The shorter list goes into the index.
            var small = a <= b ? first : second;
            var smallCount = a <= b ? a : b;
            var large = a <= b ? second : first;
            var largeCount = a <= b ? b : a;
            var index = _pairs ??= new PairIndex();
            if (index.Reset(smallCount))
            {
                var all = true;
                for (var i = 0; i < smallCount && all; i++)
                {
                    var (k0, k1) = Pair(small + 16 * i);
                    all = index.InsertFirst(k0, k1, i);
                }
                if (all)
                {
                    for (var j = 0; j < largeCount; j++)
                    {
                        var (k0, k1) = Pair(large + 16 * j);
                        if (index.Find(k0, k1) >= 0) return true;
                    }
                    return false;
                }
            }
        }
        for (var i = 0; i < a; i++)
            for (var j = 0; j < b; j++)
                if (Vector128.LoadUnsafe(ref *(byte*)(first + 16 * i)) == Vector128.LoadUnsafe(ref *(byte*)(second + 16 * j))) return true;
        return false;
    }

    private static (ulong, ulong) Pair(byte* pair) => (*(ulong*)pair, *(ulong*)(pair + 8));
}
