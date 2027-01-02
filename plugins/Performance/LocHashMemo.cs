using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// CLocalisation::FindByHash: a key's text, by the hash of its name. The game halves a sorted array of (hash,
/// offset) entries until it lands on the first entry not below the hash, which costs a dependent load for every
/// halving. Here where the hash landed last time is remembered on the thread that asks, and taken again when its
/// two neighbours still say it is that first entry (the one before below the hash, the one at or after it), which
/// is what the game's halvings work out for a sorted array; otherwise the halvings are done again, as the game's.
/// An empty table, or one whose count has gone wrong, is left to the game.
/// </summary>
internal sealed unsafe class LocHashMemo
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint self, ulong hash);

    /// <summary>One entry of the table: the hash of a name and the offset of its text into the language's buffer.</summary>
    internal struct Entry { internal ulong Hash; internal int Offset; }

    private const int DataAt = 0x20, CountAt = 0x2C, BufferText = 0x20, Most = 1 << 16;
    [ThreadStatic] private static Dictionary<(nint, ulong), int>? _memo;
    private IHook<FindFn>? _find;

    internal void Install(Logger log) => Part.Try(log, "the localisation's lookup by hash", () =>
    {
        var at = Sig.Find(Signatures.LocFindByHash);
        var buffer = Read(at);
        _find = Patches.Hook<FindFn>(at, (self, hash) => Find(_memo ??= [], self, hash, buffer, _find!.OriginalFunction));
    });

    /// <summary>
    /// The game's lookup, with the place the hash landed last time taken again while its two neighbours vouch for
    /// it; <paramref name="buffer"/> is the address of the game's pointer to the language's buffer.
    /// </summary>
    internal static nint Find(Dictionary<(nint, ulong), int> memo, nint self, ulong hash, nint buffer, FindFn original)
    {
        var count = *(int*)(self + CountAt);
        if (count <= 0) return original(self, hash);
        var data = (Entry*)(*(nint*)(self + DataAt));
        if (!memo.TryGetValue((self, hash), out var place) || !Lands(data, count, place, hash))
        {
            if (memo.Count >= Most) memo.Clear();
            memo[(self, hash)] = place = FirstNotBelow(data, count, hash);
        }
        if (place == count || data[place].Hash != hash) return 0;
        return *(nint*)(*(nint*)buffer + BufferText) + data[place].Offset;
    }

    /// <summary>
    /// Whether <paramref name="place"/> is where <paramref name="hash"/> lands in the sorted table of <paramref name="count"/>
    /// entries at <paramref name="data"/>: the entry before it, if any, below the hash, and the entry at it, if any, not below.
    /// </summary>
    internal static bool Lands(Entry* data, int count, int place, ulong hash) =>
        (uint)place <= (uint)count && (place == 0 || data[place - 1].Hash < hash) && (place == count || data[place].Hash >= hash);

    /// <summary>The game's halvings: the first entry of the table not below <paramref name="hash"/> (the count when there is none).</summary>
    internal static int FirstNotBelow(Entry* data, int count, ulong hash)
    {
        var left = count;
        int place = 0;
        while (left > 0)
        {
            var half = left >> 1;
            var middle = place + half;
            if (data[middle].Hash < hash) { place = middle + 1; left = left - half - 1; }
            else left = half;
        }
        return place;
    }

    /// <summary>Where the lookup at <paramref name="at"/> reads the language's buffer from: the slot its last load names.</summary>
    internal static nint Read(nint at)
    {
        Expect(at + 0x6B, [0x48, 0x8B, 0x05]);                                                                             // mov rax,[rip+disp32]: the buffer's slot
        Expect(at + 0x72, [0x49, 0x63, 0x48, 0x08, 0x48, 0x03, 0x48, 0x20, 0x48, 0x8B, 0xC1, 0xC3]);                        // movsxd rcx,[r8+8]; add rcx,[rax+20h]; mov rax,rcx; ret
        return at + 0x72 + *(int*)(at + 0x6E);
    }

    private static void Expect(nint at, byte[] opcode)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode))
            throw new InvalidOperationException($"the localisation's lookup by hash is not as it was: {Convert.ToHexString(opcode)} expected at 0x{at:X}");
    }
}
