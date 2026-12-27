using System.Runtime.InteropServices;
using HOI4ModLoader;

namespace Performance;

internal static unsafe partial class TriggerJit
{
    private const int MostDepth = 6;

    /// <summary>Under construction: the code, the fallbacks at its end, and how many parts it asks.</summary>
    private sealed class Generator
    {
        internal readonly X64Writer Code = new();
        internal readonly List<(int At, nint Part, nint Ask, int Yes, int No)> Cold = [];
        internal int Emitted;
        internal bool NeedsCountry;

        internal (X64Writer.Spot Code, int Cold, int Emitted) Mark => (Code.Mark(), Cold.Count, Emitted);

        internal void Rollback((X64Writer.Spot Code, int Cold, int Emitted) mark)
        {
            Code.Rollback(mark.Code);
            Cold.RemoveRange(mark.Cold, Cold.Count - mark.Cold);
            Emitted = mark.Emitted;
        }
    }

    /// <summary>
    /// Makes the code that evaluates the compound trigger at <paramref name="root"/> asked as <paramref name="mode"/>
    /// (0 and, 1 nor, 2 or): the address to call as (trigger, scope) -> byte, or 0 when it cannot be made.
    /// </summary>
    private static nint Generate(nint root, byte mode)
    {
        if (root < 0x10000 || mode > 2) return 0;
        var budget = MostParts;
        var g = new Generator { NeedsCountry = _game.GameState != 0 && NeedsCountry(root, 0, ref budget) };
        var folded = TryFold(root, mode, g.NeedsCountry, out var parts, out var verdict);
        var a = g.Code;
        if (folded && verdict != Verdict.Parts)
        {
            a.Load(Reg.Rax, verdict == Verdict.True ? 1 : 0);
            a.Emit(0xC3);
            return JitCode.Commit(a.Finish()!, Frame.Leaf);
        }
        // The game's own frame: rbx the scope, rsi the country of the scope (none yet), rdi the game state.
        a.Emit(0xF3, 0x0F, 0x1E, 0xFA, 0x53, 0x56, 0x57, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x89, 0xD3, 0x31, 0xF6, 0x31, 0xFF);
        if (g.NeedsCountry && _game.TagToIndex != 0 && _game.Countries != 0) ResolveCountry(a);
        var yes = a.Label();
        var no = a.Label();
        var end = a.Label();
        if (!Emit(g, root, yes, no, 0, true, mode, folded ? parts : null)) return 0;
        a.Bind(yes);
        a.Load(Reg.Rax, 1);
        a.Jump(end);
        a.Bind(no);
        a.Emit(0x31, 0xC0);
        a.Bind(end);
        a.Emit(0x48, 0x83, 0xC4, 0x20, 0x5F, 0x5E, 0x5B, 0xC3);
        foreach (var (at, part, ask, ifYes, ifNo) in g.Cold)
        {
            // A leaf the code could not look up itself: the game's own evaluation of it.
            a.Bind(at);
            Ask(a, part, ask);
            a.JumpIf(Cc.NotEqual, ifYes);
            a.Jump(ifNo);
        }
        var code = a.Finish();
        return code == null ? 0 : JitCode.Commit(code, Frame.Trigger);
    }

    /// <summary>rdi the game state and rsi the country of the scope's tag (+8), when the game state and both its tables are there; otherwise both stay 0.</summary>
    private static void ResolveCountry(X64Writer a)
    {
        var skip = a.Label();
        a.Load(Reg.Rax, _game.GameState);
        a.Load(Reg.Rdi, Reg.Rax, 0);
        a.Emit(0x48, 0x85, 0xFF);                                         // test rdi,rdi
        a.JumpIf(Cc.Equal, skip);
        a.Load(Reg.Rax, Reg.Rbx, 8, wide: false);                         // the scope's country tag
        a.Emit(0x85, 0xC0);
        a.JumpIf(Cc.LessEqual, skip);
        a.Load(Reg.Rdx, Reg.Rdi, _game.TagToIndex + 0xC, wide: false);    // the tag table's size
        a.Emit(0x85, 0xD2, 0x39, 0xD0);                                   // test edx,edx; cmp eax,edx
        a.JumpIf(Cc.LessEqual, skip);
        a.JumpIf(Cc.AboveEqual, skip);
        a.Load(Reg.Rdx, Reg.Rdi, _game.TagToIndex);
        a.Emit(0x48, 0x85, 0xD2);
        a.JumpIf(Cc.Equal, skip);
        a.Emit(0x8B, 0x04, 0x82);                                         // mov eax,[rdx+rax*4]: the country's index
        a.Load(Reg.Rdx, Reg.Rdi, _game.Countries + 0xC, wide: false);     // the country array's size
        a.Emit(0x85, 0xD2, 0x39, 0xD0);
        a.JumpIf(Cc.LessEqual, skip);
        a.JumpIf(Cc.AboveEqual, skip);
        a.Load(Reg.Rdx, Reg.Rdi, _game.Countries);
        a.Emit(0x48, 0x85, 0xD2);
        a.JumpIf(Cc.Equal, skip);
        a.Emit(0x48, 0x8B, 0x34, 0xC2);                                   // mov rsi,[rdx+rax*8]: the country
        a.Bind(skip);
    }

    /// <summary>
    /// The evaluation of the trigger at <paramref name="node"/>, which answers by jumping to <paramref name="yes"/> or
    /// <paramref name="no"/>. A compound trigger is unrolled, its parts folded (<paramref name="parts"/>) or read from
    /// it; a scripted trigger is its inner trigger; a leaf is looked up, or asked.
    /// </summary>
    private static bool Emit(Generator g, nint node, int yes, int no, int depth, bool root, byte mode, Piece[]? parts)
    {
        var a = g.Code;
        if (node < 0x10000 || OnStack(node) || g.Emitted >= MostParts) return false;
        var vtable = *(nint*)node;
        if (vtable < 0x10000) return false;
        var may = *(nint*)(vtable + 0x10);
        var ask = *(nint*)(vtable + 0x18);
        var wanted = *(nint*)(vtable + 0x70);
        var evaluation = *(nint*)(vtable + 0xB0);
        if (!Host(ask) || !Host(may)) return false;

        // A compound trigger met as a part is asked by its own kind.
        var block = root;
        var kind = mode;
        if (!block && depth < MostDepth && ask == _game.Evaluation && AnyScope(wanted) && (*(uint*)(node + 0x24) & 0x800) == 0)
        {
            if (_game.And != 0 && evaluation == _game.And) { block = true; kind = 0; }
            else if (_game.Nor != 0 && evaluation == _game.Nor) { block = true; kind = 1; }
            else if (_game.Or != 0 && evaluation == _game.Or) { block = true; kind = 2; }
        }
        if (block)
        {
            Piece[] asked;
            int count;
            if (parts != null) (asked, count) = (parts, parts.Length);
            else if (TryFold(node, kind, g.NeedsCountry, out var folded, out var verdict))
            {
                if (verdict != Verdict.Parts) { a.Jump(verdict == Verdict.True ? yes : no); return true; }
                (asked, count) = (folded, folded.Length);
            }
            else
            {
                count = *(int*)(node + 0x14);
                if (count <= 0) { a.Jump(kind == 2 ? no : yes); return true; }
                if (count > MostParts) return false;
                var children = *(nint*)(node + 8);
                if (children < 0x10000) return false;
                asked = new Piece[count];
                for (var i = 0; i < count; i++)
                {
                    var part = *(nint*)(children + i * 8);
                    if (part < 0x10000 || OnStack(part)) return false;
                    var partVtable = *(nint*)part;
                    if (partVtable < 0x10000) return false;
                    var partMay = *(nint*)(partVtable + 0x10);
                    var partAsk = *(nint*)(partVtable + 0x18);
                    if (!Host(partMay) || !Host(partAsk)) return false;
                    asked[i] = new Piece(part, partVtable, partMay, partAsk);
                }
            }
            if (g.Emitted + count > MostParts)
            {
                if (root) return false;
                // Too many parts in all: this block is asked as a whole.
                g.Emitted++;
                Ask(a, node, evaluation);
                a.JumpIf(Cc.NotEqual, yes);
                a.Jump(no);
                return true;
            }
            var order = Schedule(asked, count, g.NeedsCountry);
            for (var slot = 0; slot < count; slot++)
            {
                var part = asked[order[slot]];
                var last = slot + 1 == count;
                var next = last ? (kind == 2 ? no : yes) : a.Label();
                if (Never(part.May))
                {
                    // A part that never ends the block early is evaluated in place, towards the next part or the block's answer.
                    var (partYes, partNo) = kind == 0 ? (next, no) : kind == 1 ? (no, next) : (yes, next);
                    if (!Emit(g, part.Node, partYes, partNo, depth + 1, false, 0, null)) return false;
                }
                else
                {
                    // As the game asks: the part's answer, then whether it may end the block.
                    g.Emitted++;
                    Ask(a, part.Node, part.Ask);
                    a.JumpIf(kind == 0 ? Cc.NotEqual : Cc.Equal, next);
                    Ask(a, part.Node, part.May);
                    a.JumpIf(Cc.Equal, kind == 2 ? yes : no);
                    if (last) a.Jump(next);
                }
                if (!last) a.Bind(next);
            }
            return true;
        }

        // A scripted trigger is its inner trigger (+0x60), asked for the expected answer (+0x58).
        if (depth < MostDepth && _game.Scripted != 0 && evaluation == _game.Scripted && ask == _game.Evaluation && AnyScope(wanted))
        {
            var inner = *(nint*)(node + 0x60);
            var expected = *(byte*)(node + 0x58);
            if (inner >= 0x10000 && !OnStack(inner) && expected <= 1 && (*(uint*)(inner + 0x24) & 0x800) == 0)
            {
                var mark = g.Mark;
                if (Emit(g, inner, expected == 1 ? yes : no, expected == 1 ? no : yes, depth + 1, false, 0, null)) return true;
                g.Rollback(mark);
            }
        }

        g.Emitted++;
        if (Inline(g, node, vtable, evaluation, yes, no)) return true;
        if (_game.Evaluation != 0 && ask == _game.Evaluation && Host(evaluation))
        {
            if (AnyScope(wanted))
            {
                Ask(a, node, evaluation);
                a.JumpIf(Cc.NotEqual, yes);
                a.Jump(no);
                return true;
            }
            if (CountryScope(wanted))
            {
                // Outside a country scope the game's own evaluation decides: it checks the scope's kind.
                var cold = Cold(g, node, ask, yes, no);
                a.CompareMemory(Reg.Rbx, 8, 0);
                a.JumpIf(Cc.LessEqual, cold);
                Ask(a, node, evaluation);
                a.JumpIf(Cc.NotEqual, yes);
                a.Jump(no);
                return true;
            }
        }
        Ask(a, node, ask);
        a.JumpIf(Cc.NotEqual, yes);
        a.Jump(no);
        return true;
    }

    /// <summary>Asks a part (rcx) with the scope (rdx = rbx) through <paramref name="function"/>, leaving the answer in al.</summary>
    private static void Ask(X64Writer a, nint part, nint function)
    {
        a.Load(Reg.Rcx, part);
        a.Emit(0x48, 0x89, 0xDA);
        a.Load(Reg.Rax, function);
        a.Call(Reg.Rax);
        a.TestAl();
    }

    /// <summary>A place at the end of the code, bound later, where the part is handed to the game's evaluation.</summary>
    private static int Cold(Generator g, nint part, nint ask, int yes, int no)
    {
        var at = g.Code.Label();
        g.Cold.Add((at, part, ask, yes, no));
        return at;
    }

    /// <summary>Without a country for the scope (rsi 0) a lookup is the game's.</summary>
    private static void NoCountry(X64Writer a, int cold)
    {
        a.Emit(0x48, 0x85, 0xF6);                                         // test rsi,rsi
        a.JumpIf(Cc.Equal, cold);
    }

    // ---- the eight read-only leaves, looked up without a call ----

    /// <summary>
    /// The leaf's own lookups in the code, when it is one of the eight kinds and the scope's country is known to the
    /// code. Where a lookup cannot vouch for its ground it jumps to the game's evaluation of the leaf.
    /// </summary>
    private static bool Inline(Generator g, nint node, nint vtable, nint evaluation, int yes, int no)
    {
        var a = g.Code;
        var ask = *(nint*)(vtable + 0x18);
        if (!g.NeedsCountry || _game.GameState == 0 || _game.TagToIndex == 0 || _game.Countries == 0 || _game.Evaluation == 0 || ask != _game.Evaluation) return false;

        if (evaluation == _game.IsMajor)
        {
            var cold = Cold(g, node, ask, yes, no);
            NoCountry(a, cold);
            a.CompareMemory(Reg.Rsi, 0x145A, *(byte*)(node + 0x58), byteWide: true);
            a.JumpIf(Cc.Equal, yes);
            a.Jump(no);
            return true;
        }

        if (evaluation == _game.HasTechnology)
        {
            var technology = *(nint*)(node + 0x68);
            if (technology < 0x10000 || *(byte*)(technology + 0x40) == 0) return false;
            var id = *(int*)(technology + _game.TechnologyId);
            if (id is < 1 or > 65535) return false;
            var index = id - 1;
            var cold = Cold(g, node, ask, yes, no);
            NoCountry(a, cold);
            a.Load(Reg.Rax, Reg.Rsi, _game.CountryTechnology);
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, cold);
            a.CompareMemory(Reg.Rax, _game.TechnologyCount, index);
            a.JumpIf(Cc.LessEqual, no);
            a.Load(Reg.Rcx, Reg.Rax, _game.TechnologyEntries);
            a.Emit(0x48, 0x85, 0xC9);
            a.JumpIf(Cc.Equal, no);
            a.Load(Reg.Rax, Reg.Rcx, index * 8);
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, no);
            a.CompareMemory(Reg.Rax, _game.TechnologyStatus, 4);
            a.JumpIf(Cc.Equal, yes);
            a.Jump(no);
            return true;
        }

        if (evaluation == _game.HasGovernment)
        {
            var ideology = *(nint*)(node + 0x58);
            if (ideology < 0x10000) return false;
            var expected = *(int*)(ideology + 8);
            var cold = Cold(g, node, ask, yes, no);
            NoCountry(a, cold);
            a.Load(Reg.Rax, Reg.Rsi, 0xF90);                 // the country's politics
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, cold);
            a.Load(Reg.Rax, Reg.Rax, 0xD0);
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, cold);
            a.Load(Reg.Rax, Reg.Rax, 0x18);
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, cold);
            a.CompareMemory(Reg.Rax, 8, expected);
            a.JumpIf(Cc.Equal, yes);
            a.Jump(no);
            return true;
        }

        if (evaluation == _game.IsNeighbor)
        {
            if (!StaticTag(node, vtable, out var tag)) return false;
            var cold = Cold(g, node, ask, yes, no);
            NoCountry(a, cold);
            ResolveTarget(a, tag, cold);
            a.Load(Reg.Rax, Reg.Rsi, 0x107C, wide: false);    // the neighbours' size
            a.Emit(0x39, 0xC8);                               // cmp eax,ecx
            a.JumpIf(Cc.LessEqual, cold);
            a.Load(Reg.Rax, Reg.Rsi, 0x1070);                 // the neighbours, a byte per country index
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, cold);
            a.Emit(0x80, 0x3C, 0x08, 0x00);                   // cmp byte [rax+rcx],0
            a.JumpIf(Cc.NotEqual, yes);
            a.Jump(no);
            return true;
        }

        if (evaluation == _game.HasWarWith)
        {
            if (!StaticTag(node, vtable, out var tag)) return false;
            var cold = Cold(g, node, ask, yes, no);
            NoCountry(a, cold);
            ResolveTarget(a, tag, cold);
            a.Load(Reg.Rax, Reg.Rsi, 0xF88);
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, cold);
            a.Load(Reg.Rdx, Reg.Rax, 0x14, wide: false);
            a.Emit(0x39, 0xCA);                               // cmp edx,ecx
            a.JumpIf(Cc.LessEqual, cold);
            a.Load(Reg.Rax, Reg.Rax, 8);
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, cold);
            a.Emit(0x48, 0x8B, 0x04, 0xC8);                   // mov rax,[rax+rcx*8]
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, no);
            a.Load(Reg.Rax, Reg.Rax, 0x2E8);
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, no);
            a.CompareMemory(Reg.Rax, 0x49, 0, byteWide: true);
            a.JumpIf(Cc.Equal, yes);
            a.Jump(no);
            return true;
        }

        if (evaluation == _game.OriginalTag)
        {
            if (!StaticTag(node, vtable, out var tag)) return false;
            var cold = Cold(g, node, ask, yes, no);
            var haveTarget = a.Label();
            var haveSource = a.Label();
            NoCountry(a, cold);
            ResolveTarget(a, tag, cold);
            // Each country's original tag, or its own when it has none (+0x130C, then +8).
            a.Load(Reg.Rcx, Reg.Rdx, 0x130C, wide: false);
            a.Emit(0x85, 0xC9);
            a.JumpIf(Cc.Greater, haveTarget);
            a.Load(Reg.Rcx, Reg.Rdx, 8, wide: false);
            a.Bind(haveTarget);
            a.Load(Reg.Rax, Reg.Rsi, 0x130C, wide: false);
            a.Emit(0x85, 0xC0);
            a.JumpIf(Cc.Greater, haveSource);
            a.Load(Reg.Rax, Reg.Rsi, 8, wide: false);
            a.Bind(haveSource);
            a.Emit(0x39, 0xC8);                               // cmp eax,ecx
            a.JumpIf(Cc.Equal, yes);
            a.Emit(0x85, 0xC0);                               // test eax,eax
            a.JumpIf(Cc.Equal, no);
            a.Emit(0x85, 0xC9);                               // test ecx,ecx
            a.JumpIf(Cc.Equal, no);
            a.Load(Reg.Rdx, Reg.Rdi, _game.TagToIndex + 0xC, wide: false);
            a.Emit(0x85, 0xD2);
            a.JumpIf(Cc.LessEqual, cold);
            a.Emit(0x39, 0xD0);                               // cmp eax,edx
            a.JumpIf(Cc.AboveEqual, cold);
            a.Emit(0x39, 0xD1);                               // cmp ecx,edx
            a.JumpIf(Cc.AboveEqual, cold);
            a.Load(Reg.Rdx, Reg.Rdi, _game.TagToIndex);
            a.Emit(0x48, 0x85, 0xD2);
            a.JumpIf(Cc.Equal, cold);
            a.Emit(0x8B, 0x04, 0x82);                         // mov eax,[rdx+rax*4]
            a.Emit(0x8B, 0x0C, 0x8A);                         // mov ecx,[rdx+rcx*4]
            a.Emit(0x39, 0xC8);
            a.JumpIf(Cc.Equal, yes);
            a.Jump(no);
            return true;
        }

        if (evaluation == _game.Tag)
        {
            if (!StaticTag(node, vtable, out var tag)) return false;
            var cold = Cold(g, node, ask, yes, no);
            // With a saved context on the scope (+0x50, +0x60) the game consults it: the leaf stays the game's.
            a.Emit(0x48, 0x83, 0x7B, 0x60, 0x00);             // cmp qword [rbx+60h],0
            a.JumpIf(Cc.NotEqual, cold);
            a.Emit(0x48, 0x83, 0x7B, 0x50, 0x00);
            a.JumpIf(Cc.NotEqual, cold);
            NoCountry(a, cold);
            ResolveTarget(a, tag, cold);
            a.Load(Reg.Rax, Reg.Rbx, 8, wide: false);         // the scope's tag
            a.Emit(0x3D);
            a.Int32((int)tag);                                // cmp eax,tag
            a.JumpIf(Cc.Equal, yes);
            a.Load(Reg.Rdx, Reg.Rdi, _game.TagToIndex + 0xC, wide: false);
            a.Emit(0x39, 0xD0);                               // cmp eax,edx
            a.JumpIf(Cc.AboveEqual, cold);
            a.Load(Reg.Rdx, Reg.Rdi, _game.TagToIndex);
            a.Emit(0x48, 0x85, 0xD2);
            a.JumpIf(Cc.Equal, cold);
            a.Emit(0x8B, 0x04, 0x82);                         // mov eax,[rdx+rax*4]
            a.Emit(0x39, 0xC8);
            a.JumpIf(Cc.Equal, yes);
            a.Jump(no);
            return true;
        }

        if (evaluation == _game.HasIdea && _game.IdeaIsCharacter != 0)
        {
            var state = *(nint*)_game.GameState;
            if (state == 0) return false;
            var ideas = *(nint*)(state + _game.IdeaDatabase);
            if (ideas == 0 || ((delegate* unmanaged<nint, nint, byte>)_game.IdeaIsCharacter)(ideas, node + 0xA0) != 0) return false;
            if (*(sbyte*)(node + 0x198) != 1) return false;
            var idea = *(nint*)(node + 0xC8);
            if (idea < 0x10000 || *(byte*)(idea + 0x38) == 0) return false;
            var cold = Cold(g, node, ask, yes, no);
            NoCountry(a, cold);
            a.Load(Reg.Rax, Reg.Rsi, 0xF90);                  // the country's politics
            a.Emit(0x48, 0x85, 0xC0);
            a.JumpIf(Cc.Equal, no);
            a.Load(Reg.Rdx, Reg.Rax, 0x5C, wide: false);      // its ideas' size
            a.Emit(0x85, 0xD2);
            a.JumpIf(Cc.LessEqual, no);
            a.Load(Reg.Rcx, Reg.Rax, 0x50);                   // its ideas
            a.Load(Reg.R8, idea);
            a.Load(Reg.Rax, (nint)(delegate* unmanaged<nint, int, nint, byte>)&Holds);
            a.Call(Reg.Rax);
            a.TestAl();
            a.JumpIf(Cc.NotEqual, yes);
            a.Jump(no);
            return true;
        }
        return false;
    }

    /// <summary>rcx the index of the country with the tag and rdx the country, when the game state's tables have it and it is alive (+0x484); else to <paramref name="cold"/>.</summary>
    private static void ResolveTarget(X64Writer a, uint tag, int cold)
    {
        a.CompareMemory(Reg.Rdi, _game.TagToIndex + 0xC, (int)tag);
        a.JumpIf(Cc.LessEqual, cold);
        a.Load(Reg.Rax, Reg.Rdi, _game.TagToIndex);
        a.Emit(0x48, 0x85, 0xC0);
        a.JumpIf(Cc.Equal, cold);
        a.Emit(0x8B, 0x0C, 0x85);                             // mov ecx,[rax+tag*4]
        a.Int32((int)(tag * 4));
        a.Load(Reg.Rdx, Reg.Rdi, _game.Countries + 0xC, wide: false);
        a.Emit(0x85, 0xD2, 0x39, 0xD1);                       // test edx,edx; cmp ecx,edx
        a.JumpIf(Cc.LessEqual, cold);
        a.JumpIf(Cc.AboveEqual, cold);
        a.Load(Reg.Rdx, Reg.Rdi, _game.Countries);
        a.Emit(0x48, 0x85, 0xD2);
        a.JumpIf(Cc.Equal, cold);
        a.Emit(0x48, 0x8B, 0x14, 0xCA);                       // mov rdx,[rdx+rcx*8]
        a.Emit(0x48, 0x85, 0xD2);
        a.JumpIf(Cc.Equal, cold);
        a.CompareMemory(Reg.Rdx, 0x484, 0);
        a.JumpIf(Cc.LessEqual, cold);
    }

    /// <summary>Whether the function never answers but false: most triggers' slot 2.</summary>
    private static bool Never(nint function)
    {
        if (function == 0) return false;
        if (function == _game.AlwaysFalse) return true;
        var code = (byte*)function;
        return Host(function) && (code[0] is 0x32 or 0x30 or 0x33 or 0x31) && code[1] == 0xC0 && code[2] == 0xC3;
    }

    /// <summary>Whether a trigger's wanted scope kinds (slot 14) are none in particular (xor eax,eax; ret).</summary>
    private static bool AnyScope(nint function) =>
        function != 0 && Host(function) && (*(byte*)function is 0x33 or 0x31) && ((byte*)function)[1] == 0xC0 && ((byte*)function)[2] == 0xC3;

    /// <summary>Whether a trigger wants a country scope (slot 14: mov eax,4; ret).</summary>
    private static bool CountryScope(nint function) =>
        function != 0 && Host(function) && *(uint*)function == 0x000004B8 && ((byte*)function)[4] == 0x00 && ((byte*)function)[5] == 0xC3;

    /// <summary>A function of the game's, or of code this plugin generated.</summary>
    private static bool Host(nint code) => code >= 0x10000 && (JitCode.IsExecuteRead(code) || Image.Game.InCode(code, 1));

    /// <summary>Compiles with the layout given: what the tests do with made-up triggers.</summary>
    internal static nint GenerateFor(JitLayout game, nint root, byte mode)
    {
        _game = game;
        return Generate(root, mode);
    }
}
