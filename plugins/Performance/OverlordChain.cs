using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Who up a country's chain of overlords is at war with (or allied to) a country and its own overlords: the game
/// gathers the other side's chain in a list on the heap and walks this side's chain against it. Here the other side's
/// chain is gathered on the stack (up to 64, else the game is asked) and the tests read the diplomatic relations
/// directly: the war test from the relation's war, the alliance test through the game's slow one.
/// </summary>
internal sealed unsafe class OverlordChain
{
    [Function(CallingConventions.Microsoft)] internal delegate nint WarFn(nint output, nint country, nint tag);
    [Function(CallingConventions.Microsoft)] internal delegate nint AllyFn(nint output, nint country, nint tag);
    /// <summary>The game's slow alliance test: (country, a tag with its index, 1, 0) -> whether they are allied.</summary>
    [Function(CallingConventions.Microsoft)] internal delegate byte AlliedSlowFn(nint country, nint tag, byte one, byte zero);

    private const int Tag = 8, Diplomacy = 0xF88, Overlord = 0x188, Relations = 8, War = 0x2E8, Most = 64;

    private static JitLayout _game = null!;
    private IHook<WarFn>? _war;
    private IHook<AllyFn>? _ally;

    /// <summary>How a chain reads the world: the country of a tag, the index of a tag, the war test and the slow alliance test.</summary>
    internal sealed class World(Func<int, nint> country, Func<int, int> index, Func<nint, int, byte> atWar, AlliedSlowFn alliedSlow)
    {
        internal readonly Func<int, nint> Country = country;
        internal readonly Func<int, int> Index = index;
        internal readonly Func<nint, int, byte> AtWar = atWar;
        internal readonly AlliedSlowFn AlliedSlow = alliedSlow;
    }

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the overlords' chains", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the overlords' chains", () =>
        {
            nint war = 0, ally = 0;
            foreach (var at in Sig.FindAll(Signatures.OverlordChain, 2))
            {
                var code = (byte*)at;
                if (code[0x141] == 0xE8) war = at;                                                                 // calls the war test
                else if (code[0x13A] == 0x45 && code[0x13B] == 0x33 && code[0x13C] == 0xC9 && code[0x13D] == 0x41 && code[0x13E] == 0xB0 && code[0x13F] == 0x01 && code[0x147] == 0xE8) ally = at; // zeroes a flag and sets one before the alliance test's call
            }
            if (war == 0 || ally == 0 || Call(war, 0x141) != Sig.Find(Signatures.AtWar)) throw new InvalidOperationException("the overlords' chains are not where they were expected");
            // The alliance test's wrapper calls the slow test right after it widens its two byte arguments.
            var wrapper = Call(ally, 0x147);
            var w = (byte*)wrapper;
            if (w[0x41] != 0x44 || w[0x42] != 0x0F || w[0x43] != 0xB6 || w[0x44] != 0xCE || w[0x45] != 0x44 || w[0x46] != 0x0F || w[0x47] != 0xB6 || w[0x48] != 0xC5 || w[0x4F] != 0xE8)
                throw new InvalidOperationException("the alliance test does not call its slow test where it was expected");
            var slow = Call(wrapper, 0x4F);
            World world = new(Country, Index, WarWith, (country, tag, one, zero) => ((delegate* unmanaged<nint, nint, byte, byte, byte>)slow)(country, tag, one, zero));
            _war = Patches.Hook<WarFn>(war, (output, country, tag) => FindWar(output, country, tag, world, () => _war!.OriginalFunction(output, country, tag)));
            _ally = Patches.Hook<AllyFn>(ally, (output, country, tag) => FindAlly(output, country, tag, world, () => _ally!.OriginalFunction(output, country, tag)));
        });
    }

    private static nint State => *(nint*)_game.GameState;

    private static int Index(int tag) => tag == 0 ? 0 : *(int*)(*(nint*)(State + _game.TagToIndex) + tag * 4L);

    private static nint Country(int tag) => *(nint*)(*(nint*)(State + _game.Countries) + Index(tag) * 8L);

    /// <summary>The target of the <c>call rel32</c> at <paramref name="at"/> + <paramref name="offset"/>.</summary>
    private static nint Call(nint at, int offset) => at + offset + 5 + *(int*)((byte*)at + offset + 1);

    /// <summary>The overlord of the country (the tag at +8), 0 when it has none.</summary>
    private static int OverlordOf(nint country) => *(int*)(*(nint*)(country + Diplomacy) + Overlord);

    /// <summary>Whether the country is at war with the country of the raw tag: not with itself or its own index; else through its relation to it, whose war (at +0x2E8) must be one that has begun (+0x49 clear).</summary>
    internal static byte WarWith(nint country, int tag)
    {
        var self = *(int*)(country + Tag);
        if (tag == self) return 0;
        if (tag != 0 && self != 0 && Index(tag) == Index(self)) return 0;
        if (self <= 0) return 0;
        var relation = *(nint*)(*(nint*)(*(nint*)(country + Diplomacy) + Relations) + Index(tag) * 8L);
        if (relation == 0) return 0;
        var war = *(nint*)(relation + War);
        return war != 0 && *(byte*)(war + 0x49) == 0 ? (byte)1 : (byte)0;
    }

    /// <summary>
    /// The first country up <paramref name="country"/>'s chain that is at war with a country of the other side's
    /// chain (the tag and its overlords): written to <paramref name="output"/> as the country and the tag; nothing when
    /// there is none, and the game's answer (<paramref name="original"/>) when that chain is longer than 64.
    /// </summary>
    internal static nint FindWar(nint output, nint country, nint tag, World world, Func<nint> original)
    {
        int* chain = stackalloc int[Most];
        var current = *(int*)tag;
        int n;
        for (n = 0; ; n++)
        {
            if (n == Most) return original();
            chain[n] = current;
            current = OverlordOf(world.Country(current));
            if (current <= 0) break;
        }
        for (var side = country; ; )
        {
            for (var i = 0; i <= n; i++)
                if (world.AtWar(side, chain[i]) != 0) return Write(output, side, chain[i]);
            var overlord = OverlordOf(side);
            if (overlord <= 0) return Write(output, 0, 0);
            side = world.Country(overlord);
        }
    }

    /// <summary>
    /// The first country up <paramref name="country"/>'s chain that is allied to a country of the other side's chain
    /// (the tag and its overlords): the same tag or index counts, else the slow test with (1, 0); written to
    /// <paramref name="output"/> as the country and the tag; nothing when there is none, and the game's answer
    /// (<paramref name="original"/>) when that chain is longer than 64.
    /// </summary>
    internal static nint FindAlly(nint output, nint country, nint tag, World world, Func<nint> original)
    {
        int* chain = stackalloc int[Most];
        var current = *(int*)tag;
        int n;
        for (n = 0; ; n++)
        {
            if (n == Most) return original();
            chain[n] = current;
            current = OverlordOf(world.Country(current));
            if (current <= 0) break;
        }
        int* pair = stackalloc int[2]; // the slow test's argument: the tag and its index
        for (var side = country; ; )
        {
            var own = *(uint*)(side + Tag);
            var ownIndex = own != 0 ? world.Index((int)own) : 0;
            for (var i = 0; i <= n; i++)
            {
                var other = (uint)chain[i];
                var otherIndex = world.Index(chain[i]);
                var allied = other == own || other != 0 && own != 0 && otherIndex == ownIndex;
                if (!allied)
                {
                    pair[0] = chain[i];
                    pair[1] = otherIndex;
                    allied = world.AlliedSlow(side, (nint)pair, 1, 0) != 0;
                }
                if (allied) return Write(output, side, chain[i]);
            }
            var overlord = OverlordOf(side);
            if (overlord <= 0) return Write(output, 0, 0);
            side = world.Country(overlord);
        }
    }

    private static nint Write(nint output, nint country, int tag)
    {
        *(nint*)output = country;
        *(int*)(output + 8) = tag;
        *(int*)(output + 12) = 0;
        return output;
    }
}
