using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Three questions the game puts to a country's diplomacy, each answered without the game's walk or call where that
/// comes out the same: whether a special relation with a reason exists for a tag (the sorted relations are searched
/// straight through the game state's tag table, the allies' too when asked), whether access was given (nothing, when
/// the access list is empty), and whether a war goal action exists (nothing, when every list of the country's access
/// manager is empty). Anything the search cannot vouch for goes to the game's own function.
/// </summary>
internal sealed unsafe class Diplomacy
{
    [Function(CallingConventions.Microsoft)] internal delegate byte SpecialRelationFn(nint diplomacy, nint tag, int reason, byte checkAllies);
    [Function(CallingConventions.Microsoft)] internal delegate byte AccessFn(nint diplomacy, nint tag);
    [Function(CallingConventions.Microsoft)] internal delegate byte WargoalActionFn(nint myTag, nint otherTag);

    /// <summary>A diplomacy's special relations (12-byte entries: a reason, then a tag), their count, the ally tags and their count; a country's diplomacy and the access list's count.</summary>
    internal const int Relations = 0x3C0, ReasonCount = 0x3CC, Allies = 0x3D8, AllyCount = 0x3E4, CountryDiplomacy = 0xF88, AccessCount = 0x74;

    // What the game's function reads, as its bytes: movsxd rax,[rcx+3CCh]; mov rsi,[rcx+3C0h]; mov rbx,[rbp+3D8h]; movsxd rax,[rbp+3E4h]; mov rcx,[rax+0F88h].
    private static readonly byte[][] RelationsReads =
    [
        [0x48, 0x63, 0x81, 0xCC, 0x03, 0x00, 0x00], [0x48, 0x8B, 0xB1, 0xC0, 0x03, 0x00, 0x00], [0x48, 0x8B, 0x9D, 0xD8, 0x03, 0x00, 0x00],
        [0x48, 0x63, 0x85, 0xE4, 0x03, 0x00, 0x00], [0x48, 0x8B, 0x88, 0x88, 0x0F, 0x00, 0x00],
    ];

    private static JitLayout _game = null!;
    private IHook<SpecialRelationFn>? _special;
    private IHook<AccessFn>? _access;
    private IHook<WargoalActionFn>? _wargoal;
    private int _accessManager;
    private readonly int[] _lists = new int[5];

    internal void Install(Logger log) => Part.Try(log, "the diplomacy's fast answers", () =>
    {
        _game = TriggerJit.Game ?? JitLayout.Resolve();
        var special = Sig.Find(Signatures.DiplomacyHasSpecialRelation);
        var wargoal = Sig.Find(Signatures.DiplomacyHasWargoalAction);
        CheckRelations(special);
        _accessManager = AccessLists(wargoal, _lists, Image.Game);
        _special = Patches.Hook<SpecialRelationFn>(special, SpecialRelation);
        _access = Patches.Hook<AccessFn>(Sig.Find(Signatures.DiplomacyHasAccessTo), Access);
        _wargoal = Patches.Hook<WargoalActionFn>(wargoal, WargoalAction);
    });

    /// <summary>Whether the game's function reads the relations, their count, the allies, their count and a country's diplomacy where expected. Throws when not.</summary>
    internal static void CheckRelations(nint special)
    {
        var code = new ReadOnlySpan<byte>((void*)special, 0x160);
        foreach (var read in RelationsReads)
            if (code.IndexOf(read) < 0) throw new InvalidOperationException($"the game's HasSpecialRelation does not read its relations with {Convert.ToHexString(read)}");
    }

    /// <summary>
    /// The country's access manager and its five lists as the game's war goal function gets them: the first callee that
    /// returns a field of its object (mov rax,[rcx+field]; ret), then the first five distinct callees that return the
    /// address of a field (lea rax,[rcx+field]; ret). Throws when there are not five.
    /// </summary>
    internal static int AccessLists(nint wargoal, int[] lists, Image image)
    {
        var code = (byte*)wargoal;
        int manager = 0, found = 0;
        for (var i = 0; i + 5 <= 0x300 && found < lists.Length; i++)
        {
            if (code[i] != 0xE8) continue;
            var calleeAt = wargoal + i + 5 + *(int*)(code + i + 1);
            if (!image.InCode(calleeAt, 8)) continue;
            var callee = (byte*)calleeAt;
            int field;
            if (manager == 0)
            {
                if (callee[0] != 0x48 || callee[1] != 0x8B || callee[2] != 0x81 || callee[7] != 0xC3) continue;
                manager = *(int*)(callee + 3);
                continue;
            }
            if (callee[0] != 0x48 || callee[1] != 0x8D) continue;
            if (callee[2] == 0x41 && callee[4] == 0xC3) field = *(sbyte*)(callee + 3);
            else if (callee[2] == 0x81 && callee[7] == 0xC3) field = *(int*)(callee + 3);
            else continue;
            if (field < 0x10 || field > 0x400 || Array.IndexOf(lists, field, 0, found) >= 0) continue;
            lists[found++] = field;
        }
        if (manager is < 0x100 or > 0x2000 || found != lists.Length) throw new InvalidOperationException("the war goal action's function does not show the access manager and its five lists");
        return manager;
    }

    private byte SpecialRelation(nint diplomacy, nint tag, int reason, byte checkAllies)
    {
        byte Ask() => _special!.OriginalFunction(diplomacy, tag, reason, checkAllies);
        if (diplomacy == 0 || tag == 0) return Ask();
        var count = *(int*)(diplomacy + ReasonCount);
        var allies = checkAllies != 0 ? *(int*)(diplomacy + AllyCount) : 0;
        if (count <= 0 && allies <= 0) return 0;
        var state = _game.GameState != 0 ? *(nint*)_game.GameState : 0;
        if (state == 0 || _game.TagToIndex == 0) return Ask();
        var tagToIndex = *(nint*)(state + _game.TagToIndex);
        var tagCount = *(int*)(state + _game.TagToIndex + 0xC);
        if (tagToIndex == 0 || tagCount <= 0) return Ask();
        var wanted = *(uint*)tag;
        var target = 0;
        if (wanted != 0)
        {
            if (wanted >= (uint)tagCount) return Ask();
            target = *(int*)(tagToIndex + wanted * 4);
        }
        if (count > 0)
        {
            var hit = Holds(*(nint*)(diplomacy + Relations), count, reason, target, tagToIndex, tagCount, out var ask);
            if (ask) return Ask();
            if (hit) return 1;
        }
        if (allies <= 0) return 0;
        var list = *(nint*)(diplomacy + Allies);
        if (list == 0) return Ask();
        for (var i = 0; i < allies; i++)
        {
            var country = ((delegate* unmanaged<nint, nint>)_game.CountryOfTag)(list + i * 4);
            if (country == 0) continue;
            var theirs = *(nint*)(country + CountryDiplomacy);
            if (theirs == 0) continue;
            var theirCount = *(int*)(theirs + ReasonCount);
            if (theirCount <= 0) continue;
            var hit = Holds(*(nint*)(theirs + Relations), theirCount, reason, target, tagToIndex, tagCount, out var ask);
            if (ask) return Ask();
            if (hit) return 1;
        }
        return 0;
    }

    private byte Access(nint diplomacy, nint tag) =>
        diplomacy == 0 ? (byte)0 : *(int*)(diplomacy + AccessCount) <= 0 ? (byte)0 : _access!.OriginalFunction(diplomacy, tag);

    private byte WargoalAction(nint myTag, nint otherTag)
    {
        var country = myTag != 0 ? ((delegate* unmanaged<nint, nint>)_game.CountryOfTag)(myTag) : 0;
        var manager = country != 0 ? *(nint*)(country + _accessManager) : 0;
        if (manager != 0 && !AnyList(manager)) return 0;
        return _wargoal!.OriginalFunction(myTag, otherTag);
    }

    /// <summary>Whether one of the five lists of the access manager holds anything.</summary>
    internal bool AnyList(nint manager)
    {
        foreach (var list in _lists)
            if (*(int*)(manager + list + 0xC) > 0) return true;
        return false;
    }

    /// <summary>
    /// Whether the sorted 12-byte relations (a reason, then a tag by its country's index in the tag table) hold one with
    /// the reason for the target's index: a branchless lower bound, then the entry it stops at. A tag outside the
    /// table asks for the game's answer instead.
    /// </summary>
    internal static bool Holds(nint relations, int count, int reason, int target, nint tagToIndex, int tagCount, out bool ask)
    {
        ask = false;
        var low = 0;
        for (var length = count; length > 1; length -= length >> 1)
        {
            var half = length >> 1;
            if (Less(relations, low + half, reason, target, tagToIndex, tagCount, ref ask)) low += half;
        }
        low += Less(relations, low, reason, target, tagToIndex, tagCount, ref ask) ? 1 : 0;
        if (low >= count) return false;
        var entry = (int*)(relations + low * 12);
        return entry[0] == reason && Index((uint)entry[1], tagToIndex, tagCount, ref ask) == target;
    }

    private static bool Less(nint relations, int index, int reason, int target, nint tagToIndex, int tagCount, ref bool ask)
    {
        var entry = (int*)(relations + index * 12);
        return entry[0] != reason ? entry[0] < reason : Index((uint)entry[1], tagToIndex, tagCount, ref ask) < target;
    }

    /// <summary>A tag's country index: 0 for no tag; one outside the table is 0 and asks for the game's answer.</summary>
    private static int Index(uint tag, nint tagToIndex, int tagCount, ref bool ask)
    {
        if (tag == 0) return 0;
        if (tag >= (uint)tagCount) { ask = true; return 0; }
        return *(int*)(tagToIndex + tag * 4);
    }
}
