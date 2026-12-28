using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A technology sharing group is asked how many of its members researched a technology. The game looks every member's
/// country up through a call, finds the technology's entry in the country's list through another, and asks the entry's
/// whole status through a third. Here the walk goes straight through the game state's tables: a member whose entry is
/// missing or blocked by every one of its exclusions does not count, one at its definition's maximum does, and in
/// between the game's status is never 4, so it is not asked.
/// </summary>
internal sealed unsafe class TechSharing
{
    [Function(CallingConventions.Microsoft)] internal delegate int CountFn(nint sharing, nint technology);

    /// <summary>The fields the count reads, each taken from the game's own code (the sharing group, a country's technology list, an entry and its definition, the game state's tables).</summary>
    internal readonly record struct Fields(int Members, int MemberCount, int Technology, int Id, int Entries, int Count, int Exclusions, int ExclusionCount,
        int Status, int Definition, int Level, int Maximum, int TagToIndex, int Countries);

    private static JitLayout _game = null!;
    private IHook<CountFn>? _hook;
    private Fields _fields;

    internal void Install(Logger log) => Part.Try(log, "the technology sharing groups' count", () =>
    {
        _game = TriggerJit.Game ?? JitLayout.Resolve();
        _fields = Read(Sig.Find(Signatures.TechSharingCount), _game.CountryOfTag, _game.TagToIndex, _game.Countries);
        _hook = Patches.Hook<CountFn>(Sig.Find(Signatures.TechSharingCount), Count);
    });

    /// <summary>
    /// The fields as the game's own function uses them: the two it reads itself, the technology list's getter it calls second,
    /// the entry's finder third and the status fourth. Throws when the game's code is not shaped that way.
    /// </summary>
    internal static Fields Read(nint function, nint countryOfTag, int tagToIndex, int countries)
    {
        var code = (byte*)function;
        nint Callee(int at)
        {
            if (code[at] != 0xE8) throw new InvalidOperationException($"the game's technology sharing count does not call at +{at:X}");
            return function + at + 5 + *(int*)(code + at + 1);
        }
        static void Expect(byte* at, int offset, byte[] opcode)
        {
            for (var i = 0; i < opcode.Length; i++)
                if (at[offset + i] != opcode[i]) throw new InvalidOperationException($"the game's code at +{offset:X} is not {Convert.ToHexString(opcode)}");
        }
        static int Displacement(byte* at, int offset, params byte[] opcode)
        {
            Expect(at, offset, opcode);
            return *(int*)(at + offset + opcode.Length);
        }
        static int Small(byte* at, int offset, params byte[] opcode)
        {
            Expect(at, offset, opcode);
            return at[offset + opcode.Length];
        }

        if (Callee(0x33) != countryOfTag) throw new InvalidOperationException("the game's technology sharing count does not look a member's country up as the triggers do");
        var technology = (byte*)Callee(0x3B);
        var find = (byte*)Callee(0x49);
        var status = (byte*)Callee(0x5C);
        if (technology[7] != 0xC3) throw new InvalidOperationException("the country's technology list is not a plain getter");
        var fields = new Fields(
            Small(code, 0x15, 0x48, 0x8B, 0x79), Small(code, 0x1B, 0x48, 0x63, 0x41),
            Displacement(technology, 0, 0x48, 0x8B, 0x81),
            Small(find, 4, 0x4C, 0x63, 0x42), Displacement(find, 0x18, 0x48, 0x8B, 0x81), Displacement(find, 0xC, 0x3B, 0x81),
            Displacement(status, 0x26, 0x4C, 0x8B, 0x92), Displacement(status, 0xC, 0x48, 0x63, 0x82),
            Displacement(status, 0x44, 0x8B, 0x88), Displacement(status, 0x70, 0x48, 0x8B, 0x83), Displacement(status, 0x7D, 0x39, 0x8B), Displacement(status, 0x77, 0x8B, 0x88),
            tagToIndex, countries);
        // An entry at its definition's maximum jumps to the status 4: the jump, then mov edi,4.
        if (status[0x83] != 0x0F || status[0x84] != 0x8D) throw new InvalidOperationException("the technology entry's status does not compare the level with the maximum there");
        var maximum = status + 0x89 + *(int*)(status + 0x85);
        if (*maximum != 0xBF || maximum[1] != 0x04) throw new InvalidOperationException("an entry at its maximum is not the status 4");
        if (fields.Technology is < 0x100 or > 0x4000 || fields.Id is < 0x10 or > 0x200 || fields.Entries < 0x20 || fields.Count != fields.Entries + 0xC
            || fields.Exclusions < 0x20 || fields.ExclusionCount != fields.Exclusions + 0xC || fields.Status < 0x40 || fields.Definition < 0x40 || fields.Level < 0x40
            || fields.Maximum is < 0x100 or > 0x1000 || fields.MemberCount != fields.Members + 0xC)
            throw new InvalidOperationException("the technology sharing count's fields are not where they were expected");
        return fields;
    }

    private int Count(nint sharing, nint technology)
    {
        if (TryCount(_fields, _game.GameState != 0 ? *(nint*)_game.GameState : 0, sharing, technology, out var count)) return count;
        return _hook!.OriginalFunction(sharing, technology);
    }

    /// <summary>
    /// How many members have the technology's entry at its definition's maximum, straight through the tables; false when the
    /// game's own function has to say (the game state is not there, a member's entry has no definition).
    /// </summary>
    internal static bool TryCount(in Fields f, nint gameState, nint sharing, nint technology, out int count)
    {
        count = 0;
        var members = *(int*)(sharing + f.MemberCount);
        if (members <= 0) return true;
        var list = *(nint*)(sharing + f.Members);
        if (list == 0 || technology == 0 || gameState == 0) return false;
        var slot = *(int*)(technology + f.Id) - 1;
        if (slot < 0) return true;
        var tagToIndex = *(nint*)(gameState + f.TagToIndex);
        var tagCount = *(int*)(gameState + f.TagToIndex + 0xC);
        var countries = *(nint*)(gameState + f.Countries);
        var countryCount = *(int*)(gameState + f.Countries + 0xC);
        if (tagToIndex == 0 || countries == 0 || countryCount <= 0) return false;
        for (var i = 0; i < members; i++)
        {
            var tag = *(uint*)(list + i * 4);
            int index = 0;
            if (tag != 0)
            {
                if (tagCount <= 0 || tag >= (uint)tagCount) continue;
                index = *(int*)(tagToIndex + tag * 4);
            }
            if (index < 0 || index >= countryCount) continue;
            var country = *(nint*)(countries + index * 8);
            if (country == 0) continue;
            var technologies = *(nint*)(country + f.Technology);
            if (technologies == 0 || slot >= *(int*)(technologies + f.Count)) continue;
            var entries = *(nint*)(technologies + f.Entries);
            var entry = entries != 0 ? *(nint*)(entries + slot * 8) : 0;
            if (entry == 0) continue;
            var exclusions = *(int*)(entry + f.ExclusionCount);
            if (exclusions > 0)
            {
                var excluded = *(nint*)(entry + f.Exclusions);
                var blocked = excluded != 0;
                for (var k = 0; blocked && k < exclusions; k++)
                {
                    var exclusion = *(nint*)(excluded + k * 8);
                    blocked = exclusion != 0 && *(int*)(exclusion + f.Status) is 6 or 1;
                }
                if (blocked) continue;
            }
            var definition = *(nint*)(entry + f.Definition);
            if (definition == 0) return false;
            if (*(int*)(entry + f.Level) >= *(int*)(definition + f.Maximum)) count++;
        }
        return true;
    }
}
