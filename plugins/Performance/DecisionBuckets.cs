using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A decision category's alert icon. The game asks every decision in the player's decision manager whether it can be
/// taken and is of the category, and the first that can clears the icon; a decision of another category is answered
/// "no" at once, before anything else is read or written. Here only the category's own decisions are asked, through an
/// index of the manager's decisions by category kept on the thread that asks. The index is used again only while the
/// manager, its decisions (every one of them, compared), their count and the game state are the same and no manager
/// was rebuilt, cleared or destroyed since; with the game's log on, or while a manager is being changed on another
/// thread, the game's own code runs.
/// </summary>
internal sealed unsafe class DecisionBuckets
{
    [Function(CallingConventions.Microsoft)] internal delegate void AlertFn(nint category, nint icon);
    [Function(CallingConventions.Microsoft)] internal delegate void ManagerFn(nint self);
    [Function(CallingConventions.Microsoft)] internal delegate nint DtorFn(nint self, uint flags);
    [Function(CallingConventions.Microsoft)] internal delegate nint CountryOfFn(nint tag);
    [Function(CallingConventions.Microsoft)] internal delegate nint ManagerOfFn(nint country);
    [Function(CallingConventions.Microsoft)] internal delegate byte CheckFn(nint decision, nint category, nint manager);

    /// <summary>The addresses the alert update's code names: its log's flag, the game state's slot, its three calls, and where a decision keeps its category.</summary>
    internal readonly record struct Places(nint Log, nint GameState, nint CountryOf, nint ManagerOf, nint Check, nint CategoryAt);

    /// <summary>What the alert update reads of the game: its log's flag, the game state's slot, the three functions it calls, and where a decision keeps its category.</summary>
    internal sealed record Game(nint Log, nint GameState, CountryOfFn CountryOf, ManagerOfFn ManagerOf, CheckFn Check, nint CategoryAt);

    /// <summary>
    /// A manager's decisions by category, in the manager's order: the first decision of each category, and for each
    /// decision the next of its category. Used again only while everything it was made from is still the same.
    /// </summary>
    internal sealed class Buckets
    {
        private readonly nint _manager, _state;
        private readonly int _epoch;
        internal readonly nint[] Decisions;
        internal readonly int[] Next;
        private readonly Dictionary<nint, int> _first = [];

        internal Buckets(nint manager, ReadOnlySpan<nint> decisions, nint state, int epoch, nint categoryAt)
        {
            _manager = manager;
            _state = state;
            _epoch = epoch;
            Decisions = [.. decisions];
            Next = new int[Decisions.Length];
            var last = new Dictionary<nint, int>();
            for (var i = 0; i < Decisions.Length; i++)
            {
                Next[i] = -1;
                var decision = Decisions[i];
                if (decision == 0) continue;
                var category = *(nint*)(decision + categoryAt);
                if (last.TryGetValue(category, out var tail)) Next[tail] = i;
                else _first[category] = i;
                last[category] = i;
            }
        }

        /// <summary>Whether the index was made from exactly these decisions: the same manager, game state and time, and every decision where it was.</summary>
        internal bool Holds(nint manager, nint* decisions, int count, nint state, int epoch) =>
            _manager == manager && _state == state && _epoch == epoch && Decisions.Length == count &&
            new ReadOnlySpan<nint>(decisions, Math.Max(count, 0)).SequenceEqual(Decisions);

        /// <summary>The first decision of <paramref name="category"/> in the manager's order, -1 without one.</summary>
        internal int First(nint category) => _first.GetValueOrDefault(category, -1);
    }

    private const int DataAt = 0x38, CountAt = 0x44, CategoryData = 0x600, WantedAt = 0x608, IconFlags = 0x75, Lit = 0x10;
    private const int IconHidden = 0x49, IconCleared = 0xF, IconLit = 0x10; // the icon's three virtuals, in bytes into its vtable
    private static int _epoch, _mutating;
    [ThreadStatic] private static Buckets? _buckets;

    private IHook<AlertFn>? _alert;
    private IHook<ManagerFn>? _rebuild, _clear;
    private IHook<DtorFn>? _dtor;

    internal void Install(Logger log) => Part.Try(log, "the decision categories' alerts", () =>
    {
        var at = Sig.Find(Signatures.DecisionAlert);
        var places = Read(at);
        var game = new Game(places.Log, places.GameState, Patches.Function<CountryOfFn>(places.CountryOf), Patches.Function<ManagerOfFn>(places.ManagerOf), Patches.Function<CheckFn>(places.Check), places.CategoryAt);
        // The three that change a manager's decisions go first: should one fail, the alert update stays the game's.
        _rebuild = Patches.Hook<ManagerFn>(Start(Signatures.DecisionRebuild), self => { Changing(); try { _rebuild!.OriginalFunction(self); } finally { Changed(); } });
        _clear = Patches.Hook<ManagerFn>(Start(Signatures.DecisionClear), self => { Changing(); try { _clear!.OriginalFunction(self); } finally { Changed(); } });
        _dtor = Patches.Hook<DtorFn>(Start(Signatures.DecisionDtor), (self, flags) => { Changing(); try { return _dtor!.OriginalFunction(self, flags); } finally { Changed(); } });
        _alert = Patches.Hook<AlertFn>(at, (category, icon) => Update(_alert!.OriginalFunction, game, category, icon));
    });

    private static nint Start(string pattern) => Sig.Function(Sig.Find(pattern)).Begin;

    private static void Changing()
    {
        Interlocked.Increment(ref _mutating);
        Interlocked.Increment(ref _epoch);
    }

    private static void Changed()
    {
        Interlocked.Increment(ref _epoch);
        Interlocked.Decrement(ref _mutating);
    }

    /// <summary>Forgets the index on this thread (the tests).</summary>
    internal static void Forget() => _buckets = null;

    /// <summary>The alert update as the game's, with only the category's own decisions asked.</summary>
    internal static void Update(AlertFn original, Game game, nint category, nint icon)
    {
        if (((delegate* unmanaged<nint, byte>)(*(nint**)icon)[IconHidden])(icon) != 0) return;
        var data = *(byte**)(category + CategoryData);
        if (data == null) { original(category, icon); return; }
        if (data[0x38] != 0 && data[0xD08] != 0) { Light(icon); return; }
        if (*(byte*)game.Log != 0 || Volatile.Read(ref _mutating) != 0) { original(category, icon); return; }
        var state = (nint)(*(byte**)game.GameState);
        var country = state == 0 ? 0 : game.CountryOf(state + (*(int*)(state + 0x520) > 0 ? 0x520 : 0x524));
        var manager = country == 0 ? 0 : game.ManagerOf(country);
        if (manager == 0) { original(category, icon); return; }

        var decisions = *(nint**)(manager + DataAt);
        var count = *(int*)(manager + CountAt);
        var wanted = *(nint*)(category + WantedAt);
        var epoch = Volatile.Read(ref _epoch);
        var buckets = _buckets;
        if (buckets == null || !buckets.Holds(manager, decisions, count, state, epoch)) _buckets = buckets = new Buckets(manager, new ReadOnlySpan<nint>(decisions, Math.Max(count, 0)), state, epoch, game.CategoryAt);
        for (var i = buckets.First(wanted); i >= 0; i = buckets.Next[i])
        {
            if (game.Check(buckets.Decisions[i], wanted, manager) == 0) continue;
            ((byte*)icon)[IconFlags] &= 0xEF;
            ((delegate* unmanaged<nint, void>)(*(nint**)icon)[IconCleared])(icon);
            return;
        }
        data = *(byte**)(category + CategoryData);
        if (data != null && data[0xD08] != 0) Light(icon);
    }

    /// <summary>The icon shown and marked lit, as the game does when the category has an alert.</summary>
    private static void Light(nint icon)
    {
        ((delegate* unmanaged<nint, void>)(*(nint**)icon)[IconLit])(icon);
        ((byte*)icon)[IconFlags] |= Lit;
    }

    /// <summary>
    /// What the alert update at <paramref name="at"/> names: its log's flag, the game state's slot, the country,
    /// manager and question calls of its loop, and where a decision keeps its category (the first thing the question
    /// compares, going straight back with "no" when it differs).
    /// </summary>
    internal static Places Read(nint at)
    {
        Expect(at + 0x4E, [0x80, 0x3D]);                                                                                 // cmp byte [rip+disp32],0: the log's flag
        Expect(at + 0x147, [0x48, 0x8B, 0x05]);                                                                           // mov rax,[rip+disp32]: the game state's slot
        Expect(at + 0x158, [0x83, 0xB8, 0x20, 0x05, 0x00, 0x00, 0x00, 0x0F, 0x4F, 0xCA]);                                 // cmp dword [rax+520h],0; cmovg ecx,edx
        Expect(at + 0x175, [0x48, 0x8B, 0x58, 0x38, 0x48, 0x63, 0x48, 0x44]);                                             // mov rbx,[rax+38h]; movsxd rcx,[rax+44h]
        Expect(at + 0x190, [0x48, 0x8B, 0x96, 0x08, 0x06, 0x00, 0x00, 0x4D, 0x8B, 0xC6, 0x48, 0x8B, 0x0B, 0xE8]);         // mov rdx,[rsi+608h]; mov r8,r14; mov rcx,[rbx]; call
        var check = Callee(at + 0x19D);
        // The question: its prologue, then the category compared, then a jump taken when it differs.
        Expect(check, [0x48, 0x89, 0x6C, 0x24, 0x20, 0x56, 0x48, 0x83, 0xEC, 0x20, 0x49, 0x8B, 0xE8, 0x48, 0x8B, 0xF1, 0x48, 0x39, 0x91]);
        Expect(check + 0x17, [0x0F, 0x85]);
        // Where that jump goes: the registers put back and "no" returned, nothing else done.
        Expect(check + 0x1D + *(int*)(check + 0x19), [0x48, 0x8B, 0x6C, 0x24, 0x48, 0x32, 0xC0, 0x48, 0x83, 0xC4, 0x20, 0x5E, 0xC3]);
        return new Places(at + 0x55 + *(int*)(at + 0x50), at + 0x14E + *(int*)(at + 0x14A), Callee(at + 0x165), Callee(at + 0x16D), check, *(int*)(check + 0x13));
    }

    private static void Expect(nint at, byte[] opcode)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode))
            throw new InvalidOperationException($"the decision categories' alert update is not as it was: {Convert.ToHexString(opcode)} expected at 0x{at:X}");
    }

    /// <summary>The function a <c>call rel32</c> at <paramref name="at"/> calls.</summary>
    private static nint Callee(nint at) => at + 5 + *(int*)(at + 1);
}
