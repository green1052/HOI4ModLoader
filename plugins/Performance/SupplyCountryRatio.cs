using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A supply node's shares to the countries consuming from it (0x12B6280, a country's supply object): for every node of
/// the supply system's array (0xE8 bytes each) whose value (0x38) is not all it keeps (0x40), the value times 100000
/// over what is left of it is the share, at most 100000; every consumer of the node (0x28 bytes: a tag at 4, a value
/// at 0x18) adds its value times the share over 100000 onto the entry (0x30 bytes) its country has in the node's list,
/// a country without one getting a new entry at the end as the game appends it; then the game's helper runs over the
/// list with the node's local factor (its base value at 0x90 times a global, over 100000, and 100000). Here the share
/// comes without the division instruction where the game's answer is fixed (a sentinel, 0, a value at or above what is
/// left, a node that keeps nothing), a consumer's country is matched against the list by one key per entry read from
/// the tag table instead of a call per comparison, and the values over 100000 are taken with the game's magic number.
/// </summary>
internal sealed unsafe class SupplyCountryRatio
{
    [Function(CallingConventions.Microsoft)] private delegate void SharesFn(byte* self);

    // movsxd rax,[r14-34h]; imul rax,[rip+disp32]: the global the node's base value is scaled with.
    private static ReadOnlySpan<byte> ScaleRead => [0x49, 0x63, 0x46, 0xCC, 0x48, 0x0F, 0xAF, 0x05];
    // mov rdx,rbx; lea rcx,[rsp+50h]; call rel32: the helper every entry of the node's list goes through.
    private static ReadOnlySpan<byte> HelperCall => [0x48, 0x8B, 0xD3, 0x48, 0x8D, 0x4C, 0x24, 0x50, 0xE8];

    /// <summary>The product of a ratio and a value the magic division is exact for.</summary>
    private const long Safe = 92233720368547L, Whole = 100000;

    private static JitLayout _game = null!;
    private static nint _scale, _helper;
    private IHook<SharesFn>? _hook;

    /// <summary>The entries' keys of the node whose consumers are gone through, kept on the thread from one node to the next.</summary>
    [ThreadStatic] private static long[]? _keys;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the supply shares", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the supply shares to the countries", () =>
        {
            var at = Sig.Find(Signatures.SupplyCountryRatio);
            (_scale, _helper) = Parts(at);
            _hook = Patches.Hook<SharesFn>(at, Run);
        });
    }

    /// <summary>
    /// The global the nodes' base values are scaled with and the helper each entry goes through, read from the first
    /// 0x360 bytes of the function at <paramref name="at"/>, where each of the two lies once.
    /// </summary>
    internal static (nint Scale, nint Helper) Parts(nint at)
    {
        var code = new ReadOnlySpan<byte>((byte*)at, 0x360);
        var scale = code.IndexOf(ScaleRead);
        var call = code.IndexOf(HelperCall);
        if (scale < 0 || call < 0 || code[(scale + 1)..].IndexOf(ScaleRead) >= 0 || code[(call + 1)..].IndexOf(HelperCall) >= 0)
            throw new InvalidOperationException("the supply shares do not read their scale and call their helper as expected");
        return (at + scale + 12 + MemoryMarshal.Read<int>(code[(scale + 8)..]), at + call + 13 + MemoryMarshal.Read<int>(code[(call + 9)..]));
    }

    private static void Run(byte* self)
    {
        var system = *(byte**)(self + 0x80);
        *(uint*)(self + 0x2C) = 0;
        var holder = *(byte**)(self + 0x78) + 8;
        var state = *(nint*)_game.GameState;
        var tags = state != 0 ? *(int**)(state + _game.TagToIndex) : null;
        var nodes = *(byte**)(system + 0xB8);
        var count = *(int*)(system + 0xC4);
        if (count <= 0) return;
        var scale = *(long*)_scale;
        var end = nodes + count * 0xE8L;
        // The helper's context: the tag holder, the node, the owner and the local factor.
        var context = stackalloc byte[0x20];
        *(nint*)context = (nint)holder;
        for (var node = nodes; node != end; node += 0xE8)
        {
            var value = *(long*)(node + 0x38);
            var kept = *(long*)(node + 0x40);
            var left = value - kept;
            if (left == 0) continue;
            var consumers = *(byte**)(node + 0xD0);
            var consumerCount = *(int*)(node + 0xDC);
            if (consumerCount > 0) Distribute(node, Ratio(value, left, kept), consumers, consumerCount, tags);

            long factor = Over(unchecked((long)*(int*)(node + 0x90) * scale), Whole) + Whole;
            *(nint*)(context + 8) = (nint)node;
            *(nint*)(context + 0x10) = (nint)self;
            *(nint*)(context + 0x18) = (nint)(&factor);
            var first = *(byte**)(node + 0xB8);
            var last = first + *(int*)(node + 0xC4) * 0x30L;
            for (; first != last; first += 0x30) ((delegate* unmanaged<byte*, byte*, void>)_helper)(context, first);
        }
    }

    /// <summary>
    /// The node's value over what is left of it, as the game's division with its check gives it and at most 100000: a
    /// sentinel value gives 100000 (the game's 0xFFFFFFFF, cut), 0 gives 0, a value at or above what is left and a node
    /// that keeps nothing give 100000 without the division, and the rest is the value times 100000 over the rest.
    /// </summary>
    internal static long Ratio(long value, long left, long kept)
    {
        if (unchecked((ulong)value + 0x7FFFFFFFFFFFFFFEUL) > 0xFFFFFFFFFFFFFFFCUL) return Whole;
        if (value == 0) return 0;
        if (value > 0 && left > 0 && value >= left && value <= Safe || kept == 0 && value < 0 && value >= -Safe) return Whole;
        var ratio = unchecked(value * Whole) / left;
        return ratio > Whole ? Whole : ratio;
    }

    /// <summary>
    /// A value over 100000 of another: the whole of it when the first is 100000 and their product would not wrap; else
    /// their product over 100000, as the game's multiplication by its magic number 0x29F16B11C6D1E109 and shift gives
    /// it: toward zero.
    /// </summary>
    internal static long Over(long first, long second)
    {
        if (first == Whole && second is >= -Safe and <= Safe) return second;
        var high = Math.BigMul(unchecked(first * second), 0x29F16B11C6D1E109, out _);
        var shifted = high >> 14;
        return shifted + (shifted >>> 63);
    }

    /// <summary>
    /// A tag's key: the tag table's index of its country, the tag 0 apart from every other; without the game state two
    /// tags are one country only when they are equal.
    /// </summary>
    internal static long Key(uint tag, int* tags) => tag == 0 ? 1L << 33 : tags != null ? tags[(int)tag] : tag | (1L << 32);

    /// <summary>
    /// Every consumer (0x28 bytes each, <paramref name="consumerCount"/> of them) of the node adds its value's share to
    /// its country's entry: the entries' countries are keyed once, the first entry with the consumer's key is its
    /// country's, and a country without an entry gets a new one at the end as the game appends it.
    /// </summary>
    internal static void Distribute(byte* node, long ratio, byte* consumers, int consumerCount, int* tags)
    {
        var entries = *(byte**)(node + 0xB8);
        var size = *(int*)(node + 0xC4);
        var keys = _keys;
        if (keys == null || keys.Length < size + consumerCount) keys = _keys = new long[Math.Max(size + consumerCount, 64)];
        for (var i = 0; i < size; i++) keys[i] = Key(*(uint*)(entries + i * 0x30L), tags);
        var end = consumers + consumerCount * 0x28L;
        for (; consumers != end; consumers += 0x28)
        {
            var tag = *(uint*)(consumers + 4);
            var wanted = Key(tag, tags);
            // An entry appended before may have moved the list.
            entries = *(byte**)(node + 0xB8);
            size = *(int*)(node + 0xC4);
            byte* slot = null;
            for (var i = 0; i < size; i++)
                if (keys[i] == wanted)
                {
                    slot = entries + i * 0x30L;
                    break;
                }
            if (slot == null)
            {
                slot = Append(node, tag);
                keys[size] = wanted;
            }
            *(long*)(slot + 8) += Over(ratio, *(long*)(consumers + 0x18));
        }
    }

    /// <summary>
    /// A new entry for the tag at the end of the node's list: the tag, then 0, 0, 0, 100000 and 0, the four bytes after
    /// the tag left as the game leaves them. A full list is grown to the room the game gives it through its allocator,
    /// the old array freed after the copy.
    /// </summary>
    private static byte* Append(byte* node, uint tag)
    {
        var entries = *(byte**)(node + 0xB8);
        var room = *(int*)(node + 0xC0);
        var size = *(int*)(node + 0xC4);
        if (size != room)
        {
            var slot = entries + size * 0x30L;
            Start(slot, tag);
            *(int*)(node + 0xC4) = size + 1;
            return slot;
        }
        var more = Room(room, size);
        var allocator = *(nint*)(node + 0xC8);
        var table = *(nint**)allocator;
        var grown = (byte*)((delegate* unmanaged<nint, nint, nint, nint>)table[1])(allocator, (nint)(more * 0x30), 8);
        var fresh = grown + size * 0x30L;
        Start(fresh, tag);
        Buffer.MemoryCopy(entries, grown, (ulong)(size * 0x30), (ulong)(size * 0x30));
        *(int*)(node + 0xC4) = 0;
        ((delegate* unmanaged<nint, nint, void>)table[2])(allocator, (nint)entries);
        *(byte**)(node + 0xB8) = grown;
        *(int*)(node + 0xC0) = more;
        *(int*)(node + 0xC4) = size + 1;
        return fresh;
    }

    /// <summary>A new entry: the tag, then 0, 0, 0, 100000 and 0.</summary>
    private static void Start(byte* slot, uint tag)
    {
        *(uint*)slot = tag;
        *(long*)(slot + 8) = 0;
        *(long*)(slot + 0x10) = 0;
        *(long*)(slot + 0x18) = 0;
        *(long*)(slot + 0x20) = Whole;
        *(long*)(slot + 0x28) = 0;
    }

    /// <summary>The room a full list of <paramref name="room"/> grows to: half again as much, as a float cut off, and room for the new entry at least.</summary>
    internal static int Room(int room, int size)
    {
        var more = (int)(room * 1.5f);
        return size + 1 > more ? size + 1 : more;
    }
}
