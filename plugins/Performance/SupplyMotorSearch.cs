using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A supply node's motorization need (0x12C4060, a node and its holder): the need is the sum over the holder's row of
/// the supply system (the array at +0x40, 0x78 bytes each) of its listed countries' nodes: every item of a node (0xE8
/// bytes) of type 2 or 3 in a province of the listed country adds the mode the target country has in the item's record
/// (a 40-byte record found by the province id and the type; its list at +0x10 of 8-byte (tag, mode) pairs) through the
/// game's motorization factor; the need goes to +0x130 and its ratio with the holder's capacity (+0x138) times 100000,
/// at most 100000, to +0x138. Here the search over the records compares both keys as one 64-bit word (0x12A3470, for
/// every caller), and every country's index is read from the tag table where the game asks for it.
/// </summary>
internal sealed unsafe class SupplyMotorSearch
{
    [Function(CallingConventions.Microsoft)] private delegate byte* SearchFn(byte* list, int* key);
    [Function(CallingConventions.Microsoft)] private delegate void NeedFn(byte* node, byte* holder);

    // cmp dword ptr [rcx],0; mov rdi,[rax+disp32]: the supply system's place in the game state.
    private static ReadOnlySpan<byte> SystemRead => [0x83, 0x39, 0x00, 0x48, 0x8B, 0xB8];
    // lea rcx,[r13+60h]; mov r8d,[r15+8]; lea rdx,[rsp+68h]; call rel32: the motorization factor (the item's modes, the out value, the tag, the mode).
    private static ReadOnlySpan<byte> FactorCall => [0x49, 0x8D, 0x4D, 0x60, 0x45, 0x8B, 0x47, 0x08, 0x48, 0x8D, 0x54, 0x24, 0x68, 0xE8];

    private static JitLayout _game = null!;
    private static int _system;
    private static nint _factor;
    private IHook<SearchFn>? _search;
    private IHook<NeedFn>? _need;

    /// <summary>Installs the two hooks, the need only with its search.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the motorization need", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the supply records' search", () => _search = Patches.Hook<SearchFn>(Sig.Find(Signatures.SupplyMotorSearch), Search));
        if (_search == null) return;
        Part.Try(log, "the motorization need", () =>
        {
            var at = Sig.Find(Signatures.SupplyMotorNeed);
            (_system, _factor) = Parts(at);
            _need = Patches.Hook<NeedFn>(at, Need);
        });
    }

    /// <summary>
    /// Where the function at <paramref name="at"/> reads the supply system in the game state (the displacement of its
    /// read) and the motorization factor it calls: both read from the function's first 0x520 bytes, where each lies once.
    /// </summary>
    internal static (int System, nint Factor) Parts(nint at)
    {
        var code = new ReadOnlySpan<byte>((byte*)at, 0x520);
        var system = code.IndexOf(SystemRead);
        var call = code.IndexOf(FactorCall);
        if (system < 0 || call < 0 || code[(system + 1)..].IndexOf(SystemRead) >= 0 || code[(call + 1)..].IndexOf(FactorCall) >= 0)
            throw new InvalidOperationException("the motorization need does not read its supply system and call its factor as expected");
        return (MemoryMarshal.Read<int>(code[(system + 6)..]), at + call + 18 + MemoryMarshal.Read<int>(code[(call + 14)..]));
    }

    /// <summary>
    /// The first record of the list (its array, its count at +0x0C) whose two ints are not less than the key's, as one
    /// signed word each: the record when it is the key's, else the list's end.
    /// </summary>
    internal static byte* Search(byte* list, int* key)
    {
        var first = *(byte**)list;
        var count = *(int*)(list + 0x0C);
        var end = first + count * 40L;
        if (count <= 0) return end;
        var wanted = Pack(key[0], key[1]);
        nint length = count;
        while (length > 0)
        {
            var half = length >> 1;
            var middle = first + half * 40;
            if (Pack(*(int*)middle, *(int*)(middle + 4)) < wanted)
            {
                first = middle + 40;
                length -= half + 1;
            }
            else length = half;
        }
        return first != end && Pack(*(int*)first, *(int*)(first + 4)) == wanted ? first : end;
    }

    /// <summary>Two signed ints as one unsigned word in their order: each moved up by 2^31, so the lesser signed is the lesser unsigned.</summary>
    internal static ulong Pack(int first, int second) => ((ulong)(uint)(first ^ int.MinValue) << 32) | (uint)(second ^ int.MinValue);

    private void Need(byte* node, byte* holder)
    {
        var state = *(nint*)_game.GameState;
        if (state == 0)
        {
            _need!.OriginalFunction(node, holder);
            return;
        }
        var tags = *(int**)(state + _game.TagToIndex);
        var countries = *(byte***)(state + _game.Countries);
        // The map's provinces: the game state's (at +8) vtable slot 2 returns where their array is.
        var provinces = *((delegate* unmanaged<nint, nint**>)(*(nint**)(state + 8))[2])(state + 8);
        var system = *(byte**)(state + _system);
        var target = *(uint*)(*(nint*)(holder + 0x78) + 8);
        *(long*)(node + 0x130) = 0;

        var targetIndex = Index(tags, target);
        var row = *(byte**)(system + 0x40) + targetIndex * 0x78L;
        var listed = *(uint**)(row + 0x58);
        var nodes = *(byte***)(system + 0x108);
        int* key = stackalloc int[2];
        long need = 0;
        for (var t = 0; t < *(int*)(row + 0x64); t++)
        {
            var index = Index(tags, listed[t]);
            var countryTag = *(uint*)(countries[index] + 8);
            var own = nodes[index];
            var inner = *(byte**)(own + 0x80);
            var items = *(byte**)(inner + 0xB8);
            var records = own + 0x188;
            for (var k = 0; k < *(int*)(inner + 0xC4); k++)
            {
                var item = items + k * 0xE8L;
                var type = *(uint*)(item + 8);
                if (type - 2 > 1) continue;
                var province = *(int*)(item + 4);
                var provinceTag = *(uint*)(provinces[province] + 0x188);
                if (provinceTag != countryTag && (provinceTag == 0 || countryTag == 0 || Index(tags, provinceTag) != Index(tags, countryTag))) continue;

                key[0] = province;
                key[1] = (int)type;
                var mode = (byte)0;
                var hit = Search(records, key);
                if (hit != *(byte**)records + *(int*)(records + 0x0C) * 40L) mode = Mode(hit + 0x10, target, targetIndex, tags);
                long value;
                ((delegate* unmanaged<byte*, long*, uint, byte, long*>)_factor)(item + 0x60, &value, target, mode);
                need += value;
            }
        }

        *(long*)(node + 0x130) = need;
        var capacity = (long)*(int*)(holder + 0x138) * 100000;
        long ratio;
        if (need == 0) ratio = 100000;
        else if (capacity <= unchecked((long)0x8000000000000001UL)) ratio = 0xFFFFFFFFL;   // the game's mov eax,-1: cut to 100000 below
        else ratio = unchecked(capacity * 100000) / need;
        *(long*)(node + 0x138) = ratio < 100000 ? ratio : 100000;
    }

    /// <summary>A tag's country: the tag table's entry, the tag 0 the country 0.</summary>
    private static int Index(int* tags, uint tag) => tag == 0 ? 0 : tags[(int)tag];

    /// <summary>
    /// The mode the target country has in a record's list of 8-byte (tag, mode) pairs (its array, its count at +0x0C),
    /// in the order of the countries' indices: the first pair not before the target's is the target's when its tag is
    /// the target's or its country's index is not after the target's; else 0.
    /// </summary>
    internal static byte Mode(byte* list, uint target, int targetIndex, int* tags)
    {
        var first = *(byte**)list;
        var count = *(int*)(list + 0x0C);
        var last = first + count * 8L;
        var length = count;
        while (length > 0)
        {
            var half = length >> 1;
            var middle = first + half * 8;
            var tag = *(uint*)middle;
            if (tag != target && Index(tags, tag) < targetIndex)
            {
                first = middle + 8;
                length -= half + 1;
            }
            else length = half;
        }
        if (first == last) return 0;
        var found = *(uint*)first;
        return found == target || targetIndex >= Index(tags, found) ? first[4] : (byte)0;
    }
}
