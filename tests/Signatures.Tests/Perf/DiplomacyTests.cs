using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The diplomacy's three questions: the search through sorted relations on made-up entries against a plain walk over
/// them, and the game's own two functions showing the fields the answers read.
/// </summary>
public unsafe class DiplomacyTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    private static void Put(nint entries, int index, int reason, int tag)
    {
        *(int*)(entries + index * 12) = reason;
        *(int*)(entries + index * 12 + 4) = tag;
    }

    [Fact]
    public void TheRelationsHoldWhatAWalkOverThemFinds()
    {
        var tags = (nint)NativeMemory.AllocZeroed(8 * 4);
        var entries = (nint)NativeMemory.AllocZeroed(64 * 12);
        try
        {
            for (var i = 0; i < 8; i++) *(int*)(tags + i * 4) = i;
            *(int*)(tags + 6 * 4) = 1; // the seventh tag is an alias of the second country
            int Tag(int entry) => *(int*)(entries + entry * 12 + 4);
            int Reason(int entry) => *(int*)(entries + entry * 12);
            int Index(int tag) => tag == 0 ? 0 : tag < 8 ? *(int*)(tags + tag * 4) : -1;
            bool Walk(int count, int reason, int target) => Enumerable.Range(0, count).Any(i => Reason(i) == reason && Index(Tag(i)) == target);

            // Sorted by reason, then by the tag's country: the second reason twice for the third country, the third for none.
            (int Reason, int Tag)[] relations = [(1, 2), (1, 5), (2, 3), (2, 3), (3, 0)];
            for (var i = 0; i < relations.Length; i++) Put(entries, i, relations[i].Reason, relations[i].Tag);
            Assert.True(Diplomacy.Holds(entries, relations.Length, 2, 3, tags, 8, out var ask));
            Assert.False(ask);
            Assert.True(Diplomacy.Holds(entries, relations.Length, 3, 0, tags, 8, out ask));
            Assert.False(Diplomacy.Holds(entries, relations.Length, 2, 2, tags, 8, out ask));
            Assert.False(Diplomacy.Holds(entries, relations.Length, 4, 3, tags, 8, out ask));
            Assert.False(Diplomacy.Holds(entries, relations.Length, 0, 1, tags, 8, out ask));
            Assert.False(Diplomacy.Holds(entries, 1, 2, 3, tags, 8, out ask));
            Assert.True(Diplomacy.Holds(entries, 4, 2, 3, tags, 8, out ask));
            *(int*)(entries + 12 + 4) = 9; // a tag outside the table: the game's to say
            Diplomacy.Holds(entries, relations.Length, 1, 5, tags, 8, out ask);
            Assert.True(ask);

            var random = new Random(7);
            for (var round = 0; round < 300; round++)
            {
                var count = random.Next(1, 40);
                var made = Enumerable.Range(0, count).Select(_ => (Reason: random.Next(0, 4), Tag: random.Next(0, 8))).ToArray();
                Array.Sort(made, (a, b) => a.Reason != b.Reason ? a.Reason.CompareTo(b.Reason) : Index(a.Tag).CompareTo(Index(b.Tag)));
                for (var i = 0; i < count; i++) Put(entries, i, made[i].Reason, made[i].Tag);
                var reason = random.Next(-1, 5);
                var target = random.Next(-1, 8);
                var holds = Diplomacy.Holds(entries, count, reason, target, tags, 8, out ask);
                Assert.False(ask);
                Assert.Equal(Walk(count, reason, target), holds);
            }
        }
        finally { NativeMemory.Free((void*)tags); NativeMemory.Free((void*)entries); }
    }

    [Fact]
    public void TheGamesFunctionsShowTheRelationsAndTheAccessManagerWithItsFiveLists()
    {
        var image = Game.Value;
        Diplomacy.CheckRelations(image.FindAll(Performance.Signatures.DiplomacyHasSpecialRelation)[0]);
        var lists = new int[5];
        var manager = Diplomacy.AccessLists(image.FindAll(Performance.Signatures.DiplomacyHasWargoalAction)[0], lists, image);
        Assert.Equal(0xFA0, manager);
        Assert.Equal(new[] { 0x28, 0x70, 0xE8, 0xA0, 0x100 }, lists);
    }
}
