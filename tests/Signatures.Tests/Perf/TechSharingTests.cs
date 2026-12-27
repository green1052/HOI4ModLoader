using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A technology sharing group on made-up data: the count walks the game state's tables and the entries, and asks the
/// game only when an entry has no definition; and the fields come from the game's own function.
/// </summary>
public unsafe class TechSharingTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    private static readonly TechSharing.Fields F = new(0x18, 0x24, 0x100, 0x38, 0x88, 0x94, 0xC8, 0xD4, 0x170, 0x160, 0x174, 0x3DC, 0x200, 0x300);

    [Fact]
    public void TheCountWalksTheTablesAndAsksTheGameOnlyWhenAnEntryHasNoDefinition()
    {
        var m = (nint)NativeMemory.AllocZeroed(0x8000);
        try
        {
            var state = m + 0x1000;
            var tags = m + 0x1400;
            for (var i = 0; i < 8; i++) *(int*)(tags + i * 4) = i;
            var countries = m + 0x1500;
            *(nint*)(state + F.TagToIndex) = tags;
            *(int*)(state + F.TagToIndex + 0xC) = 8;
            *(nint*)(state + F.Countries) = countries;
            *(int*)(state + F.Countries + 0xC) = 8;
            for (var i = 0; i < 8; i++) *(nint*)(countries + i * 8) = m + 0x3000 + i * 0x400;

            var members = m + 0x2400;
            foreach (var (i, tag) in new[] { (0, 1u), (1, 2u), (2, 3u), (3, 4u), (4, 99u), (5, 0u) }) *(uint*)(members + i * 4) = tag;
            *(nint*)(m + 0x2000 + F.Members) = members;
            *(int*)(m + 0x2000 + F.MemberCount) = 6;
            *(int*)(m + 0x2800 + F.Id) = 3; // the third technology: slot 2

            // Four countries with a technology list of five entries; the third entry is each one's.
            for (var i = 0; i < 4; i++)
            {
                var list = m + 0x4000 + i * 0x200;
                *(nint*)(m + 0x3000 + i * 0x400 + F.Technology) = list;
                *(int*)(list + F.Count) = 5;
                var entries = m + 0x5000 + i * 0x100;
                *(nint*)(list + F.Entries) = entries;
                var entry = m + 0x6000 + i * 0x100;
                *(nint*)(entries + 2 * 8) = entry;
                *(nint*)(entry + F.Definition) = m + 0x7000 + i * 0x40;
                *(int*)(m + 0x7000 + i * 0x40 + F.Maximum) = 3;
            }
            *(int*)(m + 0x6000 + F.Level) = 3; // the first country's entry, at the maximum: counts
            *(int*)(m + 0x6100 + F.Level) = 2; // the second's, below it: no
            // Blocked by every exclusion (statuses 6 and 1): no, although at the maximum.
            var exclusions = m + 0x1800;
            *(nint*)(m + 0x6200 + F.Exclusions) = exclusions;
            *(int*)(m + 0x6200 + F.ExclusionCount) = 2;
            *(nint*)(exclusions) = m + 0x1880;
            *(nint*)(exclusions + 8) = m + 0x1890;
            *(int*)(m + 0x1880 + F.Status) = 6;
            *(int*)(m + 0x1890 + F.Status) = 1;
            *(int*)(m + 0x6200 + F.Level) = 5;
            // One exclusion not blocking (status 2): asked on, and below the maximum: no.
            *(nint*)(m + 0x6300 + F.Exclusions) = m + 0x1810;
            *(int*)(m + 0x6300 + F.ExclusionCount) = 2;
            *(nint*)(m + 0x1810) = m + 0x18A0;
            *(nint*)(m + 0x1818) = m + 0x18B0;
            *(int*)(m + 0x18A0 + F.Status) = 6;
            *(int*)(m + 0x18B0 + F.Status) = 2;

            // Members 1, 2, 3 and 4 are the second to the fifth country here (the fifth has no technology list); 99 is no tag; tag 0 is the first country.
            Assert.True(TechSharing.TryCount(F, state, m + 0x2000, m + 0x2800, out var count));
            Assert.Equal(1, count);

            *(int*)(m + 0x6300 + F.Level) = 3;
            Assert.True(TechSharing.TryCount(F, state, m + 0x2000, m + 0x2800, out count));
            Assert.Equal(2, count);
            *(int*)(m + 0x6100 + F.Level) = 4;
            Assert.True(TechSharing.TryCount(F, state, m + 0x2000, m + 0x2800, out count));
            Assert.Equal(3, count);
            *(int*)(m + 0x4200 + F.Count) = 2; // the second country's list ends before the slot: no entry, no
            Assert.True(TechSharing.TryCount(F, state, m + 0x2000, m + 0x2800, out count));
            Assert.Equal(2, count);

            // An entry without a definition is the game's to judge.
            *(nint*)(m + 0x6000 + F.Definition) = 0;
            Assert.False(TechSharing.TryCount(F, state, m + 0x2000, m + 0x2800, out _));
            // Nothing to walk: no members, or a technology without a slot.
            *(int*)(m + 0x2000 + F.MemberCount) = 0;
            Assert.True(TechSharing.TryCount(F, state, m + 0x2000, m + 0x2800, out count));
            Assert.Equal(0, count);
            *(int*)(m + 0x2000 + F.MemberCount) = 6;
            Assert.True(TechSharing.TryCount(F, state, m + 0x2000, m + 0x2C00, out count));
            Assert.Equal(0, count);
            // No game state, or no country table: the game's.
            Assert.False(TechSharing.TryCount(F, 0, m + 0x2000, m + 0x2800, out _));
            *(nint*)(state + F.Countries) = 0;
            Assert.False(TechSharing.TryCount(F, state, m + 0x2000, m + 0x2800, out _));
        }
        finally { NativeMemory.Free((void*)m); }
    }

    [Fact]
    public void TheFieldsAreTheOnesTheGamesOwnFunctionUses()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.TechSharingCount)[0];
        Assert.Equal(at, image.Function(at).Begin);
        var country = image.Function(image.FindAll(Performance.Signatures.CountryOfTag)[0]).Begin;
        var f = TechSharing.Read(at, country, 0x1234, 0x5678);
        Assert.Equal((0x18, 0x24, 0xF60, 0x38, 0x88, 0x94, 0xC8, 0xD4, 0x170, 0x160, 0x174, 0x3DC, 0x1234, 0x5678),
            (f.Members, f.MemberCount, f.Technology, f.Id, f.Entries, f.Count, f.Exclusions, f.ExclusionCount, f.Status, f.Definition, f.Level, f.Maximum, f.TagToIndex, f.Countries));
    }
}
