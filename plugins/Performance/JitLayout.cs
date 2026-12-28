using System.Runtime.InteropServices;
using HOI4ModLoader;

namespace Performance;

/// <summary>
/// What the generated code refers to in the game, read from its code where the game's own functions use it: the
/// addresses of globals and functions, and the fields its instructions name.
/// </summary>
internal sealed unsafe class JitLayout
{
    // ---- triggers ----

    /// <summary>The slots holding the game state and the country tag manager.</summary>
    internal nint GameState, CountryTags;
    /// <summary>Bytes the game sets while it profiles or logs triggers: generated code stands back then.</summary>
    internal nint ProfilingFlag, TriggerLogFlag;
    /// <summary>The game's thread local storage index: a thread's context (its pointer, then +0x28) must exist before its triggers are compiled.</summary>
    internal nint TlsIndex;
    /// <summary>Every trigger's evaluation (vtable slot 3), the always-false stub (slot 2 of most triggers), and the country lookup every leaf makes.</summary>
    internal nint Evaluation, AlwaysFalse, CountryOfTag;
    /// <summary>The evaluations (vtable slot 22) of the compound triggers and of the eight read-only leaf triggers.</summary>
    internal nint And, Nor, Or, Scripted, IsMajor, HasGovernment, OriginalTag, Tag, IsNeighbor, HasWarWith, HasTechnology, HasIdea;
    /// <summary>Whether an idea token names a character idea (idea database, token): such a leaf is left to the game.</summary>
    internal nint IdeaIsCharacter;
    /// <summary>CGameState: the table from a tag to the country's index, the country array, the ideas' database.</summary>
    internal int TagToIndex, Countries, IdeaDatabase;
    /// <summary>A country's technology list, a technology's id, the list's entries and their count, and an entry's status (4: researched).</summary>
    internal int CountryTechnology, TechnologyId, TechnologyEntries, TechnologyCount, TechnologyStatus;

    // ---- formulas ----

    /// <summary>The formula's evaluation, the scope guard it constructs and destroys around the nodes, and the scripted value's evaluation a node's multiplier and addend go through.</summary>
    internal nint FormulaEvaluation, ScopeGuardConstructor, ScopeGuardDestructor, ScriptedValue;

    /// <summary>Reads everything; throws when the game's code is not shaped as expected.</summary>
    internal static JitLayout Resolve() => Resolve(Image.Game);

    /// <summary>Reads everything from <paramref name="image"/> (the running game, or hoi4.exe mapped as data by the tests); throws when its code is not shaped as expected.</summary>
    internal static JitLayout Resolve(Image image)
    {
        nint Find(string pattern) => image.FindAll(pattern)[0];
        nint Slot(nint vtable, int index) => image.Pointer(vtable + index * 8); // as linked: the tests map the exe elsewhere than it prefers
        var g = new JitLayout
        {
            And = Find(Signatures.AndTrigger), Nor = Find(Signatures.NorTrigger), Or = Find(Signatures.OrTrigger),
            Evaluation = Find(Signatures.TriggerEvaluation), CountryOfTag = image.Function(Find(Signatures.CountryOfTag)).Begin,
            AlwaysFalse = Slot(image.VTable(Signatures.AndTriggerClass), 2), Scripted = Slot(image.VTable(Signatures.ScriptedTriggerClass), 22),
            Tag = Slot(image.VTable(Signatures.TagTriggerClass), 22), OriginalTag = Slot(image.VTable(Signatures.OriginalTagTriggerClass), 22),
            IsNeighbor = Slot(image.VTable(Signatures.IsNeighborTriggerClass), 22), HasWarWith = Slot(image.VTable(Signatures.HasWarWithTriggerClass), 22),
            IsMajor = Slot(image.VTable(Signatures.IsMajorTriggerClass), 22), HasGovernment = Slot(image.VTable(Signatures.HasGovernmentTriggerClass), 22),
            HasTechnology = Slot(image.VTable(Signatures.HasTechnologyTriggerClass), 22), HasIdea = Slot(image.VTable(Signatures.HasIdeaTriggerClass), 22),
        };
        // CCountryTag::GetCountry: mov rdi,[game state] ... mov rax,[rdi+countries]; mov rax,[rax+rcx*8]. The index comes from its callee's mov eax,[rax+rdx*4]
        // after mov rax,[rcx+tag table], at +0xB8: the callee checks two logging flags first.
        g.GameState = Rip(g.CountryOfTag, [0x48, 0x8B, 0x3D], 0x140);
        g.Countries = Field(g.CountryOfTag, [0x48, 0x8B, 0x87], 0x140);
        g.TagToIndex = Field(Callee(image, g.CountryOfTag, 0x100, 0x120, [0x40, 0x53, 0x48, 0x83, 0xEC, 0x30]), [0x48, 0x8B, 0x81], 0xC0);
        if (g.TagToIndex == 0 || g.Countries == 0) throw new InvalidOperationException("the country lookup does not show the game state's tag table and country array");
        g.TlsIndex = ThreadLocal(g.CountryOfTag);
        g.CountryTags = Rip(Find(Signatures.TagFromText), [0x48, 0x8B, 0x0D], 0x20);
        // The trigger evaluation's `cmp byte [flag],0` (trigger logging), and the one in the function it calls first (the profiler).
        const int logCompare = 0x68, profilerCall = 0x3F;
        var evaluation = (byte*)g.Evaluation;
        if (evaluation[logCompare] != 0x80 || evaluation[logCompare + 1] != 0x3D || evaluation[logCompare + 6] != 0 || evaluation[profilerCall] != 0xE8)
            throw new InvalidOperationException("a trigger's evaluation does not show its logging and profiling flags");
        g.TriggerLogFlag = g.Evaluation + logCompare + 7 + *(int*)(evaluation + logCompare + 2);
        var profiler = g.Evaluation + profilerCall + 5 + *(int*)(evaluation + profilerCall + 1);
        if (*(byte*)profiler != 0x48 || *(byte*)(profiler + 0x23) != 0x80 || *(byte*)(profiler + 0x24) != 0x3D || *(byte*)(profiler + 0x29) != 0)
            throw new InvalidOperationException("the trigger profiler does not show its flag");
        g.ProfilingFlag = profiler + 0x2A + *(int*)(profiler + 0x25);

        // has_technology: the country's technology list is a getter (mov rax,[rcx+d]; ret), the technology is found by movsxd r8,[rdx+id] with the list's count and entries, and the entry's status is compared with 4.
        var lookup = Callee(image, g.HasTechnology, 0x40, 0x80, [0x48, 0x83, 0xEC, 0x38, 0x4C, 0x63, 0x42]);
        g.CountryTechnology = Field(Callee(image, g.HasTechnology, 0x30, 0x60, [0x48, 0x8B, 0x81]), [0x48, 0x8B, 0x81], 8);
        g.TechnologyId = *(sbyte*)(lookup + 3);
        g.TechnologyCount = Field(lookup, [0x3B, 0x81], 0x40);
        g.TechnologyEntries = Field(lookup, [0x48, 0x8B, 0x81], 0x40);
        g.TechnologyStatus = Field(g.HasTechnology, [0x83, 0xB8], 0x100, 4); // not the list's own count, compared with 0 before the lookup
        if (g.CountryTechnology is < 0x100 or > 0x4000 || g.TechnologyId is < 0x10 or > 0x200 || g.TechnologyEntries < 0x20 || g.TechnologyCount != g.TechnologyEntries + 0xC || g.TechnologyStatus < 0x40)
            throw new InvalidOperationException("has_technology does not show the technology list's fields as expected");

        // has_idea: mov rax,[game state] ... mov rcx,[rax+ideas]; and the token check called right before the country lookup.
        g.IdeaDatabase = Field(g.HasIdea, [0x48, 0x8B, 0x88], 0x200);
        var code = (byte*)g.HasIdea;
        for (var i = 0; i + 5 < 0x300; i++)
        {
            if (code[i] != 0xE8) continue;
            var target = g.HasIdea + i + 5 + *(int*)(code + i + 1);
            if (target == g.CountryOfTag) break;
            if (image.InCode(target, 1)) g.IdeaIsCharacter = target;
        }
        if (g.IdeaDatabase == 0 || g.IdeaIsCharacter == 0) throw new InvalidOperationException("has_idea does not show the ideas' database and its token check");
        ForFormulas(image, g);
        return g;
    }

    /// <summary>Only what the formulas need.</summary>
    internal static JitLayout ForFormulas()
    {
        var g = new JitLayout();
        ForFormulas(Image.Game, g);
        return g;
    }

    // The formula's evaluation calls the scope guard's constructor first and its destructor last.
    private static void ForFormulas(Image image, JitLayout g)
    {
        g.FormulaEvaluation = image.FindAll(Signatures.FormulaEvaluation)[0];
        g.ScriptedValue = image.FindAll(Signatures.ScriptedValue)[0];
        nint first = 0;
        var code = (byte*)g.FormulaEvaluation;
        for (var i = 0; i + 5 < 0x240; i++)
        {
            if (code[i] != 0xE8) continue;
            var target = g.FormulaEvaluation + i + 5 + *(int*)(code + i + 1);
            if (!image.InCode(target, 1)) continue;
            if (first == 0) first = target;
            g.ScopeGuardDestructor = target;
        }
        g.ScopeGuardConstructor = first;
        if (first == 0 || first == g.ScopeGuardDestructor || first == g.ScriptedValue || g.ScopeGuardDestructor == g.ScriptedValue)
            throw new InvalidOperationException("the formula's evaluation does not show its scope guard");
    }

    /// <summary>The address a rip-relative <paramref name="opcode"/> names (<c>mov reg,[rip+disp]</c>) within <paramref name="within"/> bytes of <paramref name="at"/>. 0 when there is none.</summary>
    private static nint Rip(nint at, byte[] opcode, int within)
    {
        var code = new ReadOnlySpan<byte>((void*)at, within);
        for (var i = 0; i + opcode.Length + 4 <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return at + i + opcode.Length + 4 + MemoryMarshal.Read<int>(code[(i + opcode.Length)..]);
        return 0;
    }

    /// <summary>
    /// The displacement after <paramref name="opcode"/> (<c>mov/cmp reg,[base+disp32]</c>: its last byte is that ModRM) within
    /// <paramref name="within"/> bytes of <paramref name="at"/>, followed by the byte <paramref name="then"/> (-1: whatever). 0 when there is none.
    /// </summary>
    private static int Field(nint at, byte[] opcode, int within, int then = -1)
    {
        var code = new ReadOnlySpan<byte>((void*)at, within);
        for (var i = 0; i + opcode.Length + 4 <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode) && (then < 0 || i + opcode.Length + 4 < code.Length && code[i + opcode.Length + 4] == then))
                return MemoryMarshal.Read<int>(code[(i + opcode.Length)..]);
        return 0;
    }

    /// <summary>The first function called from [<paramref name="from"/>, <paramref name="to"/>) of <paramref name="at"/>'s code that begins with <paramref name="begins"/>. 0 when there is none.</summary>
    private static nint Callee(Image image, nint at, int from, int to, byte[] begins)
    {
        var code = new ReadOnlySpan<byte>((void*)at, to);
        for (var i = from; i + 5 <= code.Length; i++)
        {
            if (code[i] != 0xE8) continue;
            var target = at + i + 5 + MemoryMarshal.Read<int>(code[(i + 1)..]);
            if (image.InCode(target, begins.Length) && new ReadOnlySpan<byte>((void*)target, begins.Length).SequenceEqual(begins)) return target;
        }
        return 0;
    }

    /// <summary>
    /// The thread local storage index the function at <paramref name="at"/> reads (<c>mov rax,gs:[58h]; mov ecx,[index]</c>), the one every
    /// country lookup goes through. 0 when it is not there.
    /// </summary>
    private static nint ThreadLocal(nint at)
    {
        ReadOnlySpan<byte> tls = [0x65, 0x48, 0x8B, 0x04, 0x25, 0x58, 0x00, 0x00, 0x00], index = [0x8B, 0x0D];
        var code = new ReadOnlySpan<byte>((void*)at, 0x140);
        var i = code.IndexOf(tls);
        if (i < 0) return 0;
        var j = code[(i + tls.Length)..].IndexOf(index);
        return j < 0 || j > 16 ? 0 : at + i + tls.Length + j + index.Length + 4 + MemoryMarshal.Read<int>(code[(i + tls.Length + j + index.Length)..]);
    }
}
