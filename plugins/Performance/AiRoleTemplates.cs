using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The AI's best division template for a role: the game's own scoring with what it asks of a role's entries asked
/// once per scoring instead of once per template. Whether an entry is enabled, whether the country may use it and its
/// weight for the country come out the same whatever the template, so each is asked at the entry's first use and kept
/// with the entry's own value; a template's score for the entry is asked per template as before. The three numbers are
/// fixed-point shares in 100000ths, each turned into a float and then a double as the game has it, and the score is
/// (score × weight) × own. The best template over those whose tags overlap the role's wins, and over all of them when
/// none does. With a log asked for, or without the country's DLC flag, the game's own code runs. What the detour calls
/// and reads is taken from the game's code.
/// </summary>
internal sealed unsafe class AiRoleTemplates
{
    [Function(CallingConventions.Microsoft)] internal delegate nint ScoreFn(nint self, nint role, double* best, byte ignoreRoleTags, nint log, double* templateScore);

    /// <summary>
    /// What the game's code shows the scoring calls and reads: its nine calls in order (the country's tag and the tag's
    /// country, the owner's sub-object and its DLC state, a template's tags, whether a template is usable, whether a
    /// country may use an entry, and the entry's weight for a country and its score for a template), the fixed point's
    /// scale, the country's DLC flag and the template's own flag.
    /// </summary>
    internal readonly record struct Layout(
        nint Tag, nint Country, nint OwnerSub, nint DlcState, nint TemplateTags, nint Usable, nint Allowed, nint CountryWeight, nint TemplateScore,
        float Scale, int DlcFlag, int TemplateFlag);

    /// <summary>A template's tags: the ints of the array the game hands out (the data at 0, the count at 0xC).</summary>
    internal delegate ReadOnlySpan<int> TagsOf(nint template);

    /// <summary>
    /// What the scoring asks of the game: whether an entry is enabled (its virtual slot 9), whether the country may use
    /// it and its weight for the country, a template's score for it, a template's tags, and whether a template is usable.
    /// </summary>
    internal readonly record struct Asks(
        Func<nint, byte> Enabled, Func<nint, nint, byte> Allowed, Func<nint, nint, long> CountryWeight,
        Func<nint, nint, long> TemplateScore, TagsOf TemplateTags, Func<nint, nint, byte> Usable);

    // The self: its owner (at 8) and its templates (the pointers at 0x370, their count at 0x37C). The role: its tags
    // (the ints at 0x30, their count at 0x3C) and its entries (the pointers at 0x1A8, their count at 0x1B4). The
    // country's validator of templates (at 0xF68). An entry's own value (at 0x230).
    private const int Owner = 8, Templates = 0x370, TemplateCount = 0x37C, Tags = 0x30, TagCount = 0x3C, Entries = 0x1A8, EntryCount = 0x1B4, Validator = 0xF68, Own = 0x230;

    /// <summary>
    /// A role entry as a scoring keeps it: 0 not yet asked, 1 let go (not enabled, not allowed, or without a positive
    /// weight for the country), 2 with that weight and its own value.
    /// </summary>
    private struct Kept
    {
        public byte State;
        public double Weight, Own;
    }

    private const int StackCache = 256;

    // Above the stack's 256: one array per thread, and a new one while the thread's is in use by a scoring above.
    [ThreadStatic] private static Kept[]? _cache;
    [ThreadStatic] private static bool _cacheBusy;

    private static Layout _l;
    private static Asks _asks;
    private IHook<ScoreFn>? _hook;

    // The game's functions, as the detour calls them.
    private static delegate* unmanaged<nint, nint> _tag, _country, _ownerSub, _dlcState, _templateTags;
    private static delegate* unmanaged<nint, nint, byte> _allowed;
    private static delegate* unmanaged<nint, long*, nint, long*> _countryWeight, _templateScore;
    private static delegate* unmanaged<nint, nint, byte, byte> _usable;

    internal void Install(Logger log) => Part.Try(log, "the AI's role templates", () =>
    {
        var at = Sig.Find(Signatures.AiRoleTemplateScore);
        var (begin, end) = Sig.Function(at);
        _l = Read(Image.Game, at, (begin, end));
        _tag = (delegate* unmanaged<nint, nint>)_l.Tag;
        _country = (delegate* unmanaged<nint, nint>)_l.Country;
        _ownerSub = (delegate* unmanaged<nint, nint>)_l.OwnerSub;
        _dlcState = (delegate* unmanaged<nint, nint>)_l.DlcState;
        _templateTags = (delegate* unmanaged<nint, nint>)_l.TemplateTags;
        _usable = (delegate* unmanaged<nint, nint, byte, byte>)_l.Usable;
        _allowed = (delegate* unmanaged<nint, nint, byte>)_l.Allowed;
        _countryWeight = (delegate* unmanaged<nint, long*, nint, long*>)_l.CountryWeight;
        _templateScore = (delegate* unmanaged<nint, long*, nint, long*>)_l.TemplateScore;
        _asks = new Asks(Enabled, Allowed, CountryWeight, TemplateScore, TemplateTags, Usable);
        _hook = Patches.Hook<ScoreFn>(begin, Choose);
    });

    private nint Choose(nint self, nint role, double* best, byte ignoreRoleTags, nint log, double* templateScore)
    {
        if (log != 0) return _hook!.OriginalFunction(self, role, best, ignoreRoleTags, log, templateScore);
        var owner = *(nint*)(self + Owner);
        var tag = _tag(Slot1(owner));
        var validator = *(nint*)(_country(tag) + Validator);
        var dlcState = _dlcState(_ownerSub(Slot1(owner)));
        if (dlcState == 0 || *(long*)(dlcState + _l.DlcFlag) == 0)
            return _hook!.OriginalFunction(self, role, best, ignoreRoleTags, log, templateScore);
        return Score(List(*(nint**)(self + Templates), *(int*)(self + TemplateCount)), List(*(int**)(role + Tags), *(int*)(role + TagCount)),
            List(*(nint**)(role + Entries), *(int*)(role + EntryCount)), tag, validator, _l.Scale, ignoreRoleTags, _l.TemplateFlag, best, templateScore, _asks);
    }

    /// <summary>The owner's first virtual function, as the game asks it twice: for the tag and for the sub-object.</summary>
    private static nint Slot1(nint owner) => ((delegate* unmanaged<nint, nint>)(*(nint*)(*(nint*)owner + 8)))(owner);

    /// <summary>The game's list at <paramref name="items"/> with <paramref name="count"/> of them: an empty one is an empty span whatever its pointer.</summary>
    private static ReadOnlySpan<T> List<T>(T* items, int count) where T : unmanaged => count > 0 && items != null ? new ReadOnlySpan<T>(items, count) : [];

    private static byte Enabled(nint entry) => ((delegate* unmanaged<nint, byte>)(*(nint*)(*(nint*)entry + 0x48)))(entry);

    private static byte Allowed(nint entry, nint tag) => _allowed(entry, tag);

    private static long CountryWeight(nint entry, nint tag)
    {
        long value = 0;
        return *_countryWeight(entry, &value, tag);
    }

    private static long TemplateScore(nint entry, nint template)
    {
        long value = 0;
        return *_templateScore(entry, &value, template);
    }

    private static ReadOnlySpan<int> TemplateTags(nint template)
    {
        var array = _templateTags(template);
        return List((int*)*(nint*)array, *(int*)(array + 0x0C));
    }

    private static byte Usable(nint validator, nint template) => _usable(validator, template, 0);

    /// <summary>
    /// The best template, as the game's scoring has it: over the templates whose tags overlap <paramref name="roleTags"/>
    /// (over all of them when <paramref name="ignoreRoleTags"/> says so, and once more over all of them when none of the
    /// first kind wins), each template that is usable and without its flag looks at every entry (<see cref="Pass"/>).
    /// Nothing is asked for without a template.
    /// </summary>
    internal static nint Score(ReadOnlySpan<nint> templates, ReadOnlySpan<int> roleTags, ReadOnlySpan<nint> entries, nint country, nint validator,
        float scale, byte ignoreRoleTags, int templateFlag, double* best, double* templateScore, in Asks asks)
    {
        if (templates.Length <= 0) return 0;
        if (entries.Length <= StackCache)
        {
            Span<Kept> kept = stackalloc Kept[StackCache];
            return Pass(templates, roleTags, entries, country, validator, scale, ignoreRoleTags, templateFlag, best, templateScore, asks, kept[..entries.Length]);
        }
        if (_cacheBusy) return Pass(templates, roleTags, entries, country, validator, scale, ignoreRoleTags, templateFlag, best, templateScore, asks, new Kept[entries.Length]);
        if (_cache == null || _cache.Length < entries.Length) _cache = new Kept[entries.Length];
        var cache = _cache;
        _cacheBusy = true;
        try { return Pass(templates, roleTags, entries, country, validator, scale, ignoreRoleTags, templateFlag, best, templateScore, asks, cache[..entries.Length]); }
        finally { _cacheBusy = false; }
    }

    /// <summary>
    /// The passes over the templates, each entry kept in <paramref name="kept"/>. An entry is let go at its first use
    /// when it is not enabled, not allowed for <paramref name="country"/> or without a positive weight for it;
    /// otherwise its weight, its own value (at 0x230) and the template's score for it, each a fixed-point share in
    /// 100000ths over <paramref name="scale"/> made a float and then a double, give the score (score × weight) × own.
    /// The first entry through gives the best score whatever it is, a greater one after it; with each,
    /// <paramref name="best"/> takes the score and <paramref name="templateScore"/>, when given, the template's score.
    /// </summary>
    private static nint Pass(ReadOnlySpan<nint> templates, ReadOnlySpan<int> roleTags, ReadOnlySpan<nint> entries, nint country, nint validator,
        float scale, byte ignoreRoleTags, int templateFlag, double* best, double* templateScore, in Asks asks, Span<Kept> kept)
    {
        kept.Clear();
        var ignore = ignoreRoleTags;
        for (; ; )
        {
            nint bestTemplate = 0;
            var bestScore = 0.0;
            foreach (var template in templates)
            {
                if (ignore == 0 && !Overlaps(asks.TemplateTags(template), roleTags)) continue;
                if (asks.Usable(validator, template) == 0 || *(byte*)(template + templateFlag) != 0) continue;
                for (var k = 0; k < entries.Length; k++)
                {
                    var entry = entries[k];
                    ref var slot = ref kept[k];
                    if (slot.State == 0)
                    {
                        if (asks.Enabled(entry) == 0 || asks.Allowed(entry, country) == 0) { slot.State = 1; continue; }
                        var weight = Share(asks.CountryWeight(entry, country), scale);
                        if (weight <= 0.0) { slot.State = 1; continue; }
                        slot.Weight = weight;
                        slot.Own = Share(*(long*)(entry + Own), scale);
                        slot.State = 2;
                    }
                    else if (slot.State == 1) continue;

                    var given = Share(asks.TemplateScore(entry, template), scale);
                    if (given <= 0.0) continue;
                    var score = given * slot.Weight * slot.Own;
                    if (score > bestScore || bestTemplate == 0)
                    {
                        bestScore = score;
                        bestTemplate = template;
                        *best = score;
                        if (templateScore != null) *templateScore = given;
                    }
                }
            }
            if (bestTemplate != 0 || ignore != 0) return bestTemplate;
            ignore = 1;
        }
    }

    /// <summary>A fixed-point share as the game makes it a double: the whole number as a float, divided by the scale as a float, then a double.</summary>
    private static double Share(long raw, float scale) => (double)((float)raw / scale);

    /// <summary>Whether any of a template's tags is one of the role's, as the game's loop has it: none, when either list is empty.</summary>
    private static bool Overlaps(ReadOnlySpan<int> tags, ReadOnlySpan<int> roleTags)
    {
        foreach (var tag in tags)
            foreach (var roleTag in roleTags)
                if (roleTag == tag) return true;
        return false;
    }

    /// <summary>
    /// What the scoring at <paramref name="at"/> (in the function [<paramref name="function"/>]) calls and reads, from
    /// its head (the fourth argument a byte and the third a pointer: the six arguments as the detour takes them), its
    /// scale, the nine calls with what is read right after each, the overlap loop, the three shares' making and the
    /// score's, the two stores and the retry.
    /// </summary>
    internal static Layout Read(Image image, nint at, (nint Begin, nint End) function)
    {
        var (begin, end) = function;
        Expect(begin, Head, "the AI's role templates do not take six arguments as expected");
        var scale = Global(After(begin, end, ScaleRead));
        if (!image.InData(scale, 4) || *(float*)scale <= 0f) throw new InvalidOperationException("the AI's role templates do not read a positive fixed point's scale");
        var (tag, afterTag) = Call(begin, end, CallTag);
        var (country, afterCountry) = Call(afterTag, end, CallCountry);
        Expect(afterCountry, ValidatorRead, "the AI's role templates do not take the validator at the country's 0xF68");
        var (ownerSub, afterOwnerSub) = Call(afterCountry, end, CallOwnerSub);
        var (dlcState, afterDlcState) = Call(afterOwnerSub, end, CallDlcState);
        Expect(afterDlcState, DlcCompare, "the AI's role templates do not compare the DLC state's flag with 0 after their fourth call");
        var dlcFlag = *(int*)(afterDlcState + DlcCompare.Length);
        if (dlcFlag is < 0xB80 or > 0xC80 || (dlcFlag & 7) != 0) throw new InvalidOperationException($"the AI's role templates compare the DLC flag at 0x{dlcFlag:X}, not where a country keeps it");
        var afterCount = After(afterDlcState + DlcCompare.Length + 4, end, TemplatesRead);
        _ = After(afterCount, end, TemplatesList);

        _ = After(begin, end, TemplateLoop);
        var (templateTags, afterTags) = Call(afterCount, end, CallTemplateTags);
        Expect(afterTags, TagArray, "the AI's role templates do not take a template's tags as the array the detour reads");
        _ = After(afterTags, end, TagCountRead);
        _ = After(afterTags, end, TagsRead);
        _ = After(afterTags, end, OverlapLoop);
        var (usable, afterUsable) = Call(afterTags, end, CallUsable);
        Expect(afterUsable, UsableTest, "the AI's role templates do not test whether a template is usable where expected");
        var flagAt = afterUsable + UsableTest.Length + 4;
        Expect(flagAt, TemplateFlagRead, "the AI's role templates do not compare the template's own flag with 0 where expected");
        var templateFlag = *(int*)(flagAt + TemplateFlagRead.Length);
        if (templateFlag is < 0x424 or > 0x448) throw new InvalidOperationException($"the AI's role templates compare a template's flag at 0x{templateFlag:X}, not where a template keeps it");
        Expect(flagAt + TemplateFlagRead.Length + 4, FlagSet, "the AI's role templates do not let a flagged template go");
        _ = After(flagAt, end, EntriesRead);
        _ = After(begin, end, EnabledCall);
        var (allowed, afterAllowed) = Call(afterUsable, end, CallAllowed);
        Expect(afterAllowed, AllowedTest, "the AI's role templates do not test whether a country may use an entry where expected");
        var (countryWeight, afterWeight) = Call(afterAllowed, end, CallCountryWeight);
        Expect(afterWeight, WeightMath, "the AI's role templates do not make an entry's weight a share as expected");
        var (templateScore, afterScore) = Call(afterWeight, end, CallTemplateScore);
        Expect(afterScore, ScoreMath, "the AI's role templates do not make a template's score a share as expected");
        var afterOwn = After(afterScore, end, OwnMath);
        Expect(afterOwn, Product, "the AI's role templates do not multiply the shares as expected");
        _ = After(afterOwn, end, Greater);
        var afterTake = After(afterOwn, end, Take);
        Expect(afterTake, TemplateStore, "the AI's role templates do not store the template's score when asked for it");
        _ = After(afterTake, end, Retry);
        return new Layout(tag, country, ownerSub, dlcState, templateTags, usable, allowed, countryWeight, templateScore, *(float*)scale, dlcFlag, templateFlag);
    }

    // The head: mov rax,rsp; mov [rax+20h],r9b; mov [rax+18h],r8; mov [rax+10h],rdx; mov [rax+8],rcx: the fourth
    // argument a byte and the third a pointer. The scale: movss xmm10,[rip+disp32].
    private static readonly byte[] Head = [0x48, 0x8B, 0xC4, 0x44, 0x88, 0x48, 0x20, 0x4C, 0x89, 0x40, 0x18, 0x48, 0x89, 0x50, 0x10, 0x48, 0x89, 0x48, 0x08];
    private static readonly byte[] ScaleRead = [0xF3, 0x44, 0x0F, 0x10, 0x15];
    // mov rcx,[r14+8]; mov rax,[rcx]; call [rax+8]; mov rcx,rax; call (the tag), mov r15,rax; mov rcx,rax; call
    // (the country), mov rdi,[rax+0F68h]; mov rcx,[r14+8]; mov rdx,[rcx]; call [rdx+8]; mov rcx,rax; call (the owner's
    // sub-object), mov rcx,rax; call (the DLC state), cmp [rax+<the flag>],r12; movsxd rax,[r14+37Ch]; je; movaps
    // xmm8,xmm9; mov rcx,[r14+370h].
    private static readonly byte[] CallTag = [0x49, 0x8B, 0x4E, 0x08, 0x48, 0x8B, 0x01, 0xFF, 0x50, 0x08, 0x48, 0x8B, 0xC8, 0xE8];
    private static readonly byte[] CallCountry = [0x4C, 0x8B, 0xF8, 0x48, 0x8B, 0xC8, 0xE8], ValidatorRead = [0x48, 0x8B, 0xB8, 0x68, 0x0F, 0x00, 0x00];
    private static readonly byte[] CallOwnerSub = [0x49, 0x8B, 0x4E, 0x08, 0x48, 0x8B, 0x11, 0xFF, 0x52, 0x08, 0x48, 0x8B, 0xC8, 0xE8], CallDlcState = [0x48, 0x8B, 0xC8, 0xE8];
    private static readonly byte[] DlcCompare = [0x4C, 0x39, 0xA0], TemplatesRead = [0x49, 0x63, 0x86, 0x7C, 0x03, 0x00, 0x00, 0x0F, 0x84];
    private static readonly byte[] TemplatesList = [0x45, 0x0F, 0x28, 0xC1, 0x49, 0x8B, 0x8E, 0x70, 0x03, 0x00, 0x00];
    // The templates' loop: mov r14,[rcx]; test bl,bl; jne, then mov rcx,r14; call (the tags), mov r10,[rax]; movsxd
    // rax,[rax+0Ch]; movsxd r11,[rsi+3Ch]; mov rcx,[rsi+30h] and the overlap loop: each tag of the template against each
    // of the role's (cmp [rcx],eax; je), the index of a hit never -1.
    private static readonly byte[] TemplateLoop = [0x4C, 0x8B, 0x31, 0x84, 0xDB, 0x75];
    private static readonly byte[] CallTemplateTags = [0x49, 0x8B, 0xCE, 0xE8], TagArray = [0x4C, 0x8B, 0x10, 0x48, 0x63, 0x40, 0x0C];
    private static readonly byte[] TagCountRead = [0x4C, 0x63, 0x5E, 0x3C], TagsRead = [0x48, 0x8B, 0x4E, 0x30];
    private static readonly byte[] OverlapLoop = [0x8B, 0x02, 0x45, 0x33, 0xC0, 0x33, 0xD2, 0x45, 0x85, 0xDB, 0x7E, 0x1F, 0x48, 0x8B, 0x4E, 0x30, 0x39, 0x01, 0x74, 0x11, 0x41, 0xFF, 0xC0, 0x48, 0xFF, 0xC2, 0x48, 0x83, 0xC1, 0x04, 0x49, 0x3B, 0xD3, 0x7C, 0xED];
    // xor r8d,r8d; mov rdx,r14; mov rcx,rdi; call (usable); test al,al; je; cmp byte [r14+<the flag>],0; jne; mov
    // rdi,[rsi+1A8h]; movsxd rax,[rsi+1B4h].
    private static readonly byte[] CallUsable = [0x45, 0x33, 0xC0, 0x49, 0x8B, 0xD6, 0x48, 0x8B, 0xCF, 0xE8], UsableTest = [0x84, 0xC0, 0x0F, 0x84];
    private static readonly byte[] TemplateFlagRead = [0x41, 0x80, 0xBE], FlagSet = [0x00, 0x0F, 0x85];
    private static readonly byte[] EntriesRead = [0x48, 0x8B, 0xBE, 0xA8, 0x01, 0x00, 0x00, 0x48, 0x63, 0x86, 0xB4, 0x01, 0x00, 0x00];
    // The entries' loop: mov rbx,[rdi]; mov rax,[rbx]; mov rcx,rbx; call [rax+48h]; test al,al; je, mov rdx,r15; mov
    // rcx,rbx; call (allowed); test al,al; je, mov r8,r15; lea rdx,[rbp-68h]; mov rcx,rbx; call (the weight); then the
    // weight as a share: xorps xmm0,xmm0; cvtsi2ss xmm0,[rax]; divss xmm0,xmm10; cvtps2pd xmm7,xmm0; comisd xmm9,xmm7;
    // jae. The score: lea rdx,[rbp-60h]; r8 the template; call (the score) and the same into xmm2. The own value:
    // cvtsi2ss xmm0,[rbx+230h]; divss xmm0,xmm10; cvtps2pd xmm1,xmm0. The product: movaps xmm6,xmm2; mulsd xmm6,xmm7;
    // mulsd xmm6,xmm1; comisd xmm6,xmm8; ja; test r12,r12; jne.
    private static readonly byte[] EnabledCall = [0x48, 0x8B, 0x1F, 0x48, 0x8B, 0x03, 0x48, 0x8B, 0xCB, 0xFF, 0x50, 0x48, 0x84, 0xC0, 0x0F, 0x84];
    private static readonly byte[] CallAllowed = [0x49, 0x8B, 0xD7, 0x48, 0x8B, 0xCB, 0xE8], AllowedTest = [0x84, 0xC0, 0x0F, 0x84];
    private static readonly byte[] CallCountryWeight = [0x4D, 0x8B, 0xC7, 0x48, 0x8D, 0x55, 0x98, 0x48, 0x8B, 0xCB, 0xE8];
    private static readonly byte[] WeightMath = [0x0F, 0x57, 0xC0, 0xF3, 0x48, 0x0F, 0x2A, 0x00, 0xF3, 0x41, 0x0F, 0x5E, 0xC2, 0x0F, 0x5A, 0xF8, 0x66, 0x44, 0x0F, 0x2F, 0xCF, 0x0F, 0x83];
    private static readonly byte[] CallTemplateScore = [0x4D, 0x8B, 0xC6, 0x48, 0x8D, 0x55, 0xA0, 0x48, 0x8B, 0xCB, 0xE8];
    private static readonly byte[] ScoreMath = [0x0F, 0x57, 0xC0, 0xF3, 0x48, 0x0F, 0x2A, 0x00, 0xF3, 0x41, 0x0F, 0x5E, 0xC2, 0x0F, 0x5A, 0xD0, 0x66, 0x44, 0x0F, 0x2F, 0xCA, 0x0F, 0x83];
    private static readonly byte[] OwnMath = [0x0F, 0x57, 0xC0, 0xF3, 0x48, 0x0F, 0x2A, 0x83, 0x30, 0x02, 0x00, 0x00, 0xF3, 0x41, 0x0F, 0x5E, 0xC2, 0x0F, 0x5A, 0xC8];
    private static readonly byte[] Product = [0x0F, 0x28, 0xF2, 0xF2, 0x0F, 0x59, 0xF7, 0xF2, 0x0F, 0x59, 0xF1, 0x66, 0x41, 0x0F, 0x2F, 0xF0, 0x77];
    private static readonly byte[] Greater = [0x4D, 0x85, 0xE4, 0x75];
    // movaps xmm8,xmm6; mov r12,r14; mov rax,[rbp+70h]; movsd [rax],xmm6 the best; mov rax,[rbp+88h]; test rax,rax; je;
    // movsd [rax],xmm2 the template's score, when a pointer was given. The retry: mov bl,1; mov [rbp+78h],bl.
    private static readonly byte[] Take = [0x44, 0x0F, 0x28, 0xC6, 0x4D, 0x8B, 0xE6, 0x48, 0x8B, 0x45, 0x70, 0xF2, 0x0F, 0x11, 0x30];
    private static readonly byte[] TemplateStore = [0x48, 0x8B, 0x85, 0x88, 0x00, 0x00, 0x00, 0x48, 0x85, 0xC0, 0x74, 0x04, 0xF2, 0x0F, 0x11, 0x10];
    private static readonly byte[] Retry = [0xB3, 0x01, 0x88, 0x5D, 0x78];

    /// <summary>Where <paramref name="opcode"/> next is in [<paramref name="from"/>, <paramref name="to"/>): right after it.</summary>
    private static nint After(nint from, nint to, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + opcode.Length <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length;
        throw new InvalidOperationException($"the AI's role templates do not contain {Convert.ToHexString(opcode)}");
    }

    /// <summary>The function called right after <paramref name="from"/> by the first <paramref name="opcode"/> (which ends with the call), and where that call ends.</summary>
    private static (nint Target, nint Next) Call(nint from, nint to, byte[] opcode)
    {
        var at = After(from, to, opcode);
        return (Global(at), at + 4);
    }

    private static void Expect(nint at, byte[] opcode, string what)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode)) throw new InvalidOperationException(what);
    }

    /// <summary>The global a rip-relative displacement at <paramref name="at"/> names, four bytes ending the instruction.</summary>
    private static nint Global(nint at) => at + 4 + *(int*)at;
}
