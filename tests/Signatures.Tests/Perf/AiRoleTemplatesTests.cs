using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The AI's role templates on made-up data and in the installed game: the best template is the game's (the shares made
/// as the game makes them, the first entry through keeping the score, a template's tags letting it through once), each
/// entry's three asks are made once, and what the detour reads and calls is code and data.
/// </summary>
public unsafe class AiRoleTemplatesTests
{
    private const float Scale = 100000f;

    /// <summary>
    /// A made-up world: entries of 0x240 bytes (their own value at 0x230) and templates of 0x500 (their flag at
    /// 0x42C), each with what the game would answer of it, and how often each was asked.
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly byte* _entries = (byte*)NativeMemory.AllocZeroed((nuint)Count * 0x240);
        private readonly byte* _templates = (byte*)NativeMemory.AllocZeroed((nuint)Count * 0x500);
        private readonly Dictionary<nint, (bool Enabled, bool Allowed)> _entry = [];
        private readonly Dictionary<nint, long> _weight = [];
        private readonly Dictionary<nint, (int[] Tags, bool Usable)> _template = [];
        private readonly Dictionary<(nint Entry, nint Template), long> _score = [];

        internal int EnabledAsks, AllowedAsks, WeightAsks, ScoreAsks;

        private const int Count = 4;

        internal nint Entry(int i) => (nint)(_entries + i * 0x240);
        internal nint Template(int i) => (nint)(_templates + i * 0x500);

        internal void Add(int i, bool enabled, bool allowed, long weight, long own)
        {
            _entry[Entry(i)] = (enabled, allowed);
            _weight[Entry(i)] = weight;
            *(long*)(Entry(i) + 0x230) = own;
        }

        internal void Add(int i, int[] tags, bool usable, bool flagged = false)
        {
            _template[Template(i)] = (tags, usable);
            *(byte*)(Template(i) + 0x42C) = flagged ? (byte)1 : (byte)0;
        }

        internal void Score(int entry, int template, long score) => _score[(Entry(entry), Template(template))] = score;

        internal AiRoleTemplates.Asks Asks => new(
            e => { EnabledAsks++; return _entry[e].Enabled ? (byte)1 : (byte)0; },
            (e, _) => { AllowedAsks++; return _entry[e].Allowed ? (byte)1 : (byte)0; },
            (e, _) => { WeightAsks++; return _weight[e]; },
            (e, t) => { ScoreAsks++; return _score.TryGetValue((e, t), out var s) ? s : 0; },
            t => _template[t].Tags,
            (_, t) => _template[t].Usable ? (byte)1 : (byte)0);

        public void Dispose()
        {
            NativeMemory.Free(_entries);
            NativeMemory.Free(_templates);
        }
    }

    private static nint Run(World w, nint[] templates, int[] roleTags, nint[] entries, byte ignore, double* best, double* templateScore) =>
        AiRoleTemplates.Score(templates, roleTags, entries, 0x1234, 0x5678, Scale, ignore, 0x42C, best, templateScore, w.Asks);

    [Fact]
    public void TheBestTemplateIsTheGamesOwnWithEachEntryAskedOnce()
    {
        using var w = new World();
        w.Add(0, true, true, 200000, 150000);
        w.Add(1, true, true, 100000, 100000);
        w.Add(2, true, true, 0, 100000);         // without a weight: let go at its first use
        w.Add(3, false, true, 300000, 100000);   // not enabled: never asked whether the country may use it
        w.Add(0, [1], true);
        w.Add(1, [1], true);
        w.Add(2, [1], true, flagged: true);      // the game's flag: let go without a look at the entries
        w.Add(3, [1], false);                    // not usable
        w.Score(0, 0, 100000);
        w.Score(1, 0, 50000);
        w.Score(2, 0, 900000);                   // never asked: the entry was let go
        w.Score(0, 1, 200000);
        w.Score(1, 1, 100000);
        var templates = new[] { w.Template(0), w.Template(1), w.Template(2), w.Template(3) };
        var entries = new[] { w.Entry(0), w.Entry(1), w.Entry(2), w.Entry(3) };
        var best = -1.0;
        var given = -1.0;
        // The score is (score × weight) × own: the first template's best is 1 × 2 × 1.5, the second's 2 × 2 × 1.5.
        Assert.Equal(w.Template(1), Run(w, templates, [1], entries, 0, &best, &given));
        Assert.Equal(6.0, best);
        Assert.Equal(2.0, given);
        // Each entry's three asks once over both templates (the fourth's second and third never: it was let go), a
        // template's score per template and entry through.
        Assert.Equal(4, w.EnabledAsks);
        Assert.Equal(3, w.AllowedAsks);
        Assert.Equal(3, w.WeightAsks);
        Assert.Equal(4, w.ScoreAsks);
    }

    [Fact]
    public void TheSharesAreMadeAsFloatsInOrderAndTheFirstEntryThroughKeepsTheScore()
    {
        using (var w = new World())
        {
            // A weight the float cannot hold as it is: the score is what the game's float division makes of it, squared
            // in its order.
            w.Add(0, true, true, 300001, 100000);
            w.Add(0, [7], true);
            w.Score(0, 0, 300001);
            var best = 0.0;
            var given = 0.0;
            var share = (double)((float)300001 / Scale);
            Assert.Equal(w.Template(0), Run(w, [w.Template(0)], [7], [w.Entry(0)], 0, &best, &given));
            Assert.Equal(share * share, best);
            Assert.NotEqual(3.00001 * 3.00001, best);
            Assert.Equal(share, given);
        }
        using (var w = new World())
        {
            // The greatest whole number as a float, and an own value the float rounds: the doubles of the floats.
            w.Add(0, true, true, long.MaxValue, 3);
            w.Add(0, [7], true);
            w.Score(0, 0, 100000);
            var best = 0.0;
            var given = 0.0;
            Assert.Equal(w.Template(0), Run(w, [w.Template(0)], [7], [w.Entry(0)], 0, &best, &given));
            Assert.Equal(1.0 * (double)((float)long.MaxValue / Scale) * (double)((float)3 / Scale), best);
            Assert.Equal(1.0, given);
        }
        using (var w = new World())
        {
            // A negative own value makes a negative score, kept by the first entry through; a greater one after it wins.
            w.Add(0, true, true, 100000, -100000);
            w.Add(1, true, true, 100000, 50000);
            w.Add(0, [7], true);
            w.Score(0, 0, 100000);
            w.Score(1, 0, 100000);
            var best = 99.0;
            Assert.Equal(w.Template(0), Run(w, [w.Template(0)], [7], [w.Entry(0), w.Entry(1)], 1, &best, null));
            Assert.Equal(0.5, best);
        }
        using (var w = new World())
        {
            // Alone, it keeps its negative score: the first entry through gives the best score whatever it is.
            w.Add(0, true, true, 100000, -100000);
            w.Add(0, [7], true);
            w.Score(0, 0, 100000);
            var best = 99.0;
            Assert.Equal(w.Template(0), Run(w, [w.Template(0)], [7], [w.Entry(0)], 1, &best, null));
            Assert.Equal(-1.0, best);
        }
        using (var w = new World())
        {
            // A template's score of 0 is let go, as the game lets it go: nothing wins and the best is left alone.
            w.Add(0, true, true, 100000, 100000);
            w.Add(0, [7], true);
            w.Score(0, 0, 0);
            var best = 99.0;
            Assert.Equal(0, Run(w, [w.Template(0)], [7], [w.Entry(0)], 1, &best, null));
            Assert.Equal(99.0, best);
            Assert.Equal(1, w.ScoreAsks);
        }
        using (var w = new World())
        {
            // A negative weight lets the entry go without a template's score.
            w.Add(0, true, true, -5, 100000);
            w.Add(0, [7], true);
            var best = 99.0;
            Assert.Equal(0, Run(w, [w.Template(0)], [7], [w.Entry(0)], 1, &best, null));
            Assert.Equal(0, w.ScoreAsks);
        }
    }

    [Fact]
    public void WithoutAnOverlappingTemplateAllAreLookedAtOnce()
    {
        using (var w = new World())
        {
            w.Add(0, true, true, 100000, 100000);
            w.Add(0, [1], true);
            w.Add(1, [2], true);
            w.Add(2, [3], true, flagged: true);
            w.Score(0, 0, 100000);
            w.Score(0, 1, 200000);
            w.Score(0, 2, 900000);
            var templates = new[] { w.Template(0), w.Template(1), w.Template(2) };
            var entries = new[] { w.Entry(0) };
            var best = 0.0;
            // The role's tags overlap none: the first pass finds nothing, the second looks at every template whatever its tags.
            Assert.Equal(w.Template(1), Run(w, templates, [9], entries, 0, &best, null));
            Assert.Equal(2.0, best);
            Assert.Equal(1, w.EnabledAsks);
            Assert.Equal(2, w.ScoreAsks);
        }
        using (var w = new World())
        {
            // Asking to ignore the tags from the start comes to the same in one pass.
            w.Add(0, true, true, 100000, 100000);
            w.Add(0, [1], true);
            w.Add(1, [2], true);
            w.Add(2, [3], true, flagged: true);
            w.Score(0, 1, 200000);
            var templates = new[] { w.Template(0), w.Template(1), w.Template(2) };
            var entries = new[] { w.Entry(0) };
            var best = 0.0;
            Assert.Equal(w.Template(1), Run(w, templates, [9], entries, 1, &best, null));
            Assert.Equal(2.0, best);
            // No template is the game's null with nothing asked; no entry the same after both passes, the templates asked whether they are usable.
            var asked = w.EnabledAsks + w.ScoreAsks;
            best = 42.0;
            Assert.Equal(0, Run(w, [], [1], entries, 0, &best, null));
            Assert.Equal(0, Run(w, templates, [1], [], 0, &best, null));
            Assert.Equal(42.0, best);
            Assert.Equal(asked, w.EnabledAsks + w.ScoreAsks);
        }
    }

    [Fact]
    public void WhatTheScoringReadsAndCallsIsCodeAndDataOfTheInstalledGame()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = image.FindAll(Performance.Signatures.AiRoleTemplateScore)[0];
        var function = image.Function(at);
        Assert.Equal(image.Base + 0x1398780, function.Begin);
        Assert.Equal(image.Base + 0x1398C0D, function.End);
        Assert.Equal(function.Begin + 0xAC, at);
        var l = AiRoleTemplates.Read(image, at, function);
        Assert.Equal(image.Base + 0x2C0ED0, l.Tag);
        Assert.Equal(image.Base + 0xC0B990, l.Country);
        Assert.Equal(image.Base + 0x2C0E40, l.OwnerSub);
        Assert.Equal(image.Base + 0x718200, l.DlcState);
        Assert.Equal(image.Base + 0xC32BF0, l.TemplateTags);
        Assert.Equal(image.Base + 0xEE0490, l.Usable);
        Assert.Equal(image.Base + 0x152E180, l.Allowed);
        Assert.Equal(image.Base + 0x152CBB0, l.CountryWeight);
        Assert.Equal(image.Base + 0x152CD30, l.TemplateScore);
        Assert.Equal(100000f, l.Scale);
        Assert.Equal(0xBF8, l.DlcFlag);
        Assert.Equal(0x42C, l.TemplateFlag);
    }
}
