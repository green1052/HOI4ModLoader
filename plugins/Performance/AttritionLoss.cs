using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// An army's attrition: the game's own computation, with the random draws it makes per equipment slot only taken
/// where they can change the loss. The game draws for every slot with a whole item in it; a draw whose outcome cannot
/// matter (no loss possible, a loss that is whole, nothing to lose) is replaced by moving the draw counter on by one,
/// so the counter and every later draw come out the same. With a log, a desync recording or an assert on, the game's
/// own code runs. What the detour calls and reads is taken from the game's code.
/// </summary>
internal sealed unsafe class AttritionLoss
{
    [Function(CallingConventions.Microsoft)] internal delegate void AttritionFn(nint army);

    /// <summary>What the game's code shows the attrition reads and calls.</summary>
    internal readonly record struct Layout(
        nint Mult, nint Decay, nint LossCoefficient, nint GameState, nint Log, nint Desync, nint Assert, nint DrawCount, nint DrawSeed,
        nint TagCheck, nint TagIndex, nint Tracker, nint CheckType, nint RemoveEquipment, nint RecordLoss, nint CombatSide, nint CombatLog, nint RecordCombatLoss,
        int EquipmentReliability, int ArmyReliability);

    private static Layout _l;
    private IHook<AttritionFn>? _hook;

    // The game's functions, as the detour calls them.
    private static delegate* unmanaged<nint, byte> _tagCheck, _checkType;
    private static delegate* unmanaged<nint, int> _tagIndex;
    private static delegate* unmanaged<nint, nint, nint> _tracker;
    private static delegate* unmanaged<nint, nint, long, void> _removeEquipment;
    private static delegate* unmanaged<nint, int, nint, int, void> _recordLoss;
    private static delegate* unmanaged<nint, nint> _combatSide, _combatLog;
    private static delegate* unmanaged<nint, nint, int, long, void> _recordCombatLoss;

    /// <summary>The last tracker found for a manager and a theatre on the thread: asked again first.</summary>
    [ThreadStatic] private static (nint Manager, nint Theatre, nint Entry, int Index) _last;

    internal void Install(Logger log) => Part.Try(log, "the armies' attrition", () =>
    {
        var at = Sig.Find(Signatures.ArmyAttrition);
        _l = Read(at);
        _tagCheck = (delegate* unmanaged<nint, byte>)_l.TagCheck;
        _tagIndex = (delegate* unmanaged<nint, int>)_l.TagIndex;
        _tracker = (delegate* unmanaged<nint, nint, nint>)_l.Tracker;
        _checkType = (delegate* unmanaged<nint, byte>)_l.CheckType;
        _removeEquipment = (delegate* unmanaged<nint, nint, long, void>)_l.RemoveEquipment;
        _recordLoss = (delegate* unmanaged<nint, int, nint, int, void>)_l.RecordLoss;
        _combatSide = (delegate* unmanaged<nint, nint>)_l.CombatSide;
        _combatLog = (delegate* unmanaged<nint, nint>)_l.CombatLog;
        _recordCombatLoss = (delegate* unmanaged<nint, nint, int, long, void>)_l.RecordCombatLoss;
        _hook = Patches.Hook<AttritionFn>(at, Attrition);
    });

    private void Attrition(nint army)
    {
        var l = _l;
        var attrition = *(long*)(army + 0x438);
        if (attrition <= 0) return;
        var combat = *(nint*)(army + 0x3B8);
        if (combat != 0 && *(byte*)(combat + 0x234) != 0) return;
        if (*(byte*)l.Log != 0 || *(byte*)l.Desync != 0 || *(byte*)l.Assert != 0)
        {
            _hook!.OriginalFunction(army);
            return;
        }

        var multiplier = *(int*)(army + 0x20C) > 0 ? *(long*)l.Mult : 100000;
        var decay = MulDiv(attrition, *(long*)l.Decay);
        var remaining = *(long*)(army + 0x428) - decay;
        *(long*)(army + 0x428) = remaining;
        if (*(long*)(army + 0x420) < 0) *(long*)(army + 0x420) = 0;
        if (remaining < 0) *(long*)(army + 0x428) = 0;

        var tracker = Tracker(army);
        var slots = *(int*)(army + 0x374);
        if (slots <= 0) return;

        var basis = MulDiv(MulDiv(attrition, multiplier), *(long*)l.LossCoefficient);
        var count = *(uint*)l.DrawCount;
        var equipment = *(byte**)(army + 0x368);
        if (basis == 0)
        {
            // Nothing can be lost: the game would still draw once for every slot with a whole item in it.
            uint active = 0;
            for (var i = 0; i < slots; i++)
                if (*(long*)(equipment + i * 16L + 8) >= 100000) active++;
            if (active != 0) *(uint*)l.DrawCount = count + active;
            return;
        }

        var seed = *(uint*)l.DrawSeed;
        var haveBonus = false;
        long bonus = 100000;
        var lossType = 1;
        var typeKnown = false;
        for (var i = 0; i < slots; i++)
        {
            var slot = equipment + i * 16L;
            var amount = *(long*)(slot + 8);
            if (amount < 100000) continue;
            var whole = (int)(amount / 100000);
            if (whole < 1) continue;
            if (!haveBonus)
            {
                var reliability = *(nint*)(army + 0x138);
                if (reliability != 0) bonus = *(long*)(reliability + l.ArmyReliability) + 100000;
                haveBonus = true;
            }
            var type = *(nint*)slot;
            var equipmentReliability = *(long*)(type + l.EquipmentReliability);
            if (equipmentReliability > 100000) equipmentReliability = 100000;
            var lost = Lost(basis, MulDiv(equipmentReliability, bonus), whole, seed, ref count);
            if (lost <= 0) continue;
            if (!typeKnown)
            {
                lossType = *(int*)(army + 0x1B4) > 0 ? 2 : tracker != 0 && _checkType(army) != 0 ? 3 : 1;
                typeKnown = true;
            }

            // The game writes the counter before it takes anything away.
            *(uint*)l.DrawCount = count;
            var lostFixed = (long)lost * 100000;
            _removeEquipment(army + 0x348, type, lostFixed);
            equipment = *(byte**)(army + 0x368);
            if (tracker != 0) _recordLoss(tracker, lossType, type, lost);

            var combats = *(int*)(army + 0x1B4);
            if (combats > 0)
            {
                var denominator = (long)combats * 100000;
                long perCombat = 0xFFFFFFFF;
                if (denominator != 0 && (ulong)lostFixed + 0x7FFFFFFFFFFFFFFEUL <= 0xFFFFFFFFFFFFFFFCUL)
                    perCombat = unchecked((long)((ulong)lostFixed * 100000UL / (ulong)denominator));
                var list = *(nint**)(army + 0x1A8);
                for (var c = 0; c < combats; c++)
                {
                    var battle = list[c];
                    var side = *(nint*)(battle + 0x28);
                    var members = _combatSide(side);
                    var memberCount = *(int*)(members + 0x0C);
                    var onThatSide = false;
                    if (memberCount > 0)
                        for (var m = 0; m < memberCount && !onThatSide; m++) onThatSide = (*(nint**)members)[m] == army;
                    var owner = onThatSide ? side : *(nint*)(battle + 0x30);
                    _recordCombatLoss(_combatLog(owner), type, lossType, perCombat);
                }
            }
            count = *(uint*)l.DrawCount;
        }
        *(uint*)l.DrawCount = count;
    }

    /// <summary>
    /// The country's attrition tracker for the army's theatre: the one found last on this thread when it is still the
    /// manager's, else the manager's entry whose theatre handle (at 0xE0) is the theatre's (at 8), else the game's own
    /// lookup, whose answer is remembered when it is the manager's last entry.
    /// </summary>
    private nint Tracker(nint army)
    {
        var theatre = *(nint*)(army + 0xC0);
        if (theatre == 0) return 0;
        var l = _l;
        var tag = *(int*)(army + 0x1DC) > 0 ? army + 0x1DC : army + 0x1D8;
        var state = *(byte*)l.GameState != 0 ? *(nint*)l.GameState : 0;
        var allTracked = *(int*)(state + 0x520) <= 0;
        if (!(allTracked || _tagCheck(tag) != 0)) return 0;
        var index = *(int*)tag == 0 ? 0 : _tagIndex(tag);
        var manager = (*(nint**)(state + 0x880))[index];
        if (manager == 0) return 0;

        var handle = *(ulong*)(theatre + 8);
        var entries = *(nint**)(manager + 8);
        var count = *(int*)(manager + 0x14);
        if (handle != 0)
        {
            var last = _last;
            if (last.Manager == manager && last.Theatre == theatre && last.Index >= 0 && last.Index < count && entries[last.Index] == last.Entry
                && *(ulong*)(last.Entry + 0xE0) == handle)
                return last.Entry;
            for (var i = 0; i < count; i++)
            {
                var entry = entries[i];
                if (entry != 0 && *(ulong*)(entry + 0xE0) == handle)
                {
                    _last = (manager, theatre, entry, i);
                    return entry;
                }
            }
        }
        var found = _tracker(manager, theatre);
        var total = *(int*)(manager + 0x14);
        if (found != 0 && handle != 0 && total > 0 && (*(nint**)(manager + 8))[total - 1] == found)
            _last = (manager, theatre, found, total - 1);
        return found;
    }

    /// <summary>The product of two fixed-point numbers, wrapping, over 100000.</summary>
    internal static long MulDiv(long a, long b) => unchecked(a * b) / 100000;

    /// <summary>
    /// The game's draw number <paramref name="count"/> after the seed: a counter-based generator, whose result is
    /// the remainder of 100000.
    /// </summary>
    internal static long Draw(uint seed, uint count)
    {
        var c = seed - count * 0x4AD685B3u;
        var d = (c >> 8) ^ c;
        d += 0x68E31DA4u;
        var a = (d << 8) ^ d;
        c = a * 0x1B56C4E9u;
        a = (c >> 8) ^ c;
        c = a * 0x92D68CA2u;
        return (((c >> 8) ^ c) & 0x7FFFFFFFu) % 100000;
    }

    /// <summary>
    /// How many whole items a slot loses: the rate is the basis times what the reliability leaves (100000 less the
    /// reliability's share); a loss below one item is drawn for, a larger one is whole with its part drawn for and
    /// capped at the slot. A draw is taken (the counter moved on by one) for every slot the game draws for, whether its
    /// number is needed or not.
    /// </summary>
    internal static int Lost(long basis, long reliability, int count, uint seed, ref uint draws)
    {
        if (basis == 0 || reliability >= 100000)
        {
            draws++;
            return 0;
        }
        var rate = MulDiv(100000 - reliability, basis);
        var loss = (ulong)rate <= 100000 && (uint)count <= 100000 ? rate * count : MulDiv(rate, (long)count * 100000);
        if ((ulong)loss < 100000)
        {
            var current = draws;
            draws++;
            return loss == 0 ? 0 : loss > Draw(seed, current) ? 1 : 0;
        }
        var whole = (long)(int)(loss / 100000);
        var part = loss - whole * 100000;
        var at = draws;
        draws++;
        if (part > 0 && part > Draw(seed, at)) loss += 100000;
        var most = (long)count * 100000;
        if (loss > most) loss = most;
        return (int)(loss / 100000);
    }

    /// What the army's attrition at <paramref name="at"/> reads and calls, from its first 0x398 bytes: its globals
    /// (the multiplier and the decay it multiplies by, the game state, three flags), the functions it calls after the
    /// game state is read (in order: the tag check, the tag's index, the tracker, whether the army is in a combat, the
    /// loss type, and the per-slot lambda), the lambda's reads of the two reliabilities and its seven calls, the loss
    /// coefficient the lambda's first callee multiplies by, and the draw counter and seed the lambda's other callee
    /// reads, with the flag it reads after the counter is stored. The functions' own code is read from where each
    /// begins, as far as the game's code there is laid out.
    /// </summary>
    internal static Layout Read(nint at)
    {
        // The functions are laid out in parts the exception table splits: their code is read by its extent.
        const int Extent = 0x398, Lambda = 0x240, Loss = 0xE0, Draw = 0x1E0;
        var (begin, end) = (at, at + Extent);
        var mult = Global(After(begin, end, Mult));
        var decay = Global(After(begin, end, Decay));
        var logAt = After(begin, end, Compared);
        var log = Flag(logAt);
        var assert = Flag(After(logAt, end, Compared));
        var stateAt = After(begin, end, State);
        var state = Global(stateAt);
        var (tagCheck, next) = Call(stateAt, end, CallRsi);
        var (tagIndex, afterIndex) = Call(next, end, CallRsi);
        var (tracker, afterTracker) = Call(afterIndex, end, CallRdx);
        var (inCombat, afterCombat) = Call(afterTracker, end, CallRdi);
        Expect(inCombat, InCombat, "the army's combat check is not the two-instruction leaf");
        var (checkType, afterType) = Call(afterCombat, end, CallRdi);
        var (lambda, _) = Call(afterType, end, CallFrame);

        var (lambdaBegin, lambdaEnd) = (lambda, lambda + Lambda);
        var (reliabilityAt, equipmentReliability) = Displacement(lambdaBegin, lambdaEnd, EquipmentRead, 0x240, 0x480);
        var (_, armyReliability) = Displacement(reliabilityAt + 4, lambdaEnd, ArmyRead, 0x200, 0x400);
        var (draw, afterDraw) = Call(lambdaBegin, lambdaEnd, AfterAdd);
        var (loss, afterLoss) = Call(afterDraw, lambdaEnd, StoreCount);
        var (remove, afterRemove) = Call(afterLoss, lambdaEnd, R8Rbx);
        var (record, afterRecord) = Call(afterRemove, lambdaEnd, EdxDx);
        var (side, afterSide) = Call(afterRecord, lambdaEnd, Side28);
        var (combatLog, afterCombatLog) = Call(afterSide, lambdaEnd, Side30);
        var (recordCombat, _) = Call(afterCombatLog, lambdaEnd, R8Type);

        var (lossBegin, lossEnd) = (loss, loss + Loss);
        var coefficient = Global(After(lossBegin, lossEnd, LossMultiply));
        var (drawBegin, drawEnd) = (draw, draw + Draw);
        var countAt = After(drawBegin, drawEnd, CountRead);
        var count = Global(countAt);
        var seedAt = After(countAt + 4, drawEnd, SeedRead);
        var seed = Global(seedAt);
        var storeAt = After(seedAt + 4, drawEnd, CountStore);
        if (Global(storeAt) != count) throw new InvalidOperationException("the draw's counter is not stored where it was read");
        nint desync = 0;
        for (var at2 = storeAt + 4; at2 < drawEnd && desync == 0;)
        {
            at2 = After(at2, drawEnd, ComparedZero);
            if (*(byte*)(at2 + 4) == 0 && Flag(at2) != log) desync = Flag(at2);
        }
        if (desync == 0) throw new InvalidOperationException("the draw does not read a flag of its own after the counter");

        return new Layout(mult, decay, coefficient, state, log, desync, assert, count, seed,
            tagCheck, tagIndex, tracker, checkType, remove, record, side, combatLog, recordCombat, equipmentReliability, armyReliability);
    }

    // The attrition's own code: cmovg rax,[..] the multiplier and imul rcx,[..] the decay; cmp [..],bl twice (the log's
    // flag, the assert's); mov rbp,[..] the game state; then mov rcx,rsi; call (the tag check, the tag's index), mov
    // rdx,r14; call (the tracker), mov rcx,rdi; call (in a combat, the loss type), lea rcx,[rsp+30h]; call (the lambda).
    private static readonly byte[] Mult = [0x48, 0x0F, 0x4F, 0x05], Decay = [0x48, 0x0F, 0xAF, 0x0D], Compared = [0x38, 0x1D], State = [0x48, 0x8B, 0x2D];
    private static readonly byte[] CallRsi = [0x48, 0x8B, 0xCE, 0xE8], CallRdx = [0x49, 0x8B, 0xD6, 0xE8], CallRdi = [0x48, 0x8B, 0xCF, 0xE8], CallFrame = [0x48, 0x8D, 0x4C, 0x24, 0x30, 0xE8];
    private static readonly byte[] InCombat = [0x83, 0xB9, 0xB4, 0x01, 0x00, 0x00, 0x00, 0x0F, 0x9F, 0xC0, 0xC3]; // cmp dword [rcx+1B4h],0; setg al; ret
    // The lambda's: mov rax,[r14+..] the equipment's reliability, mov rax,[rcx+..] the army's; add rax,rbx; call (the
    // draw), mov [rsp+20h],esi; call (the loss), mov r8,rbx; call, mov edx,[rdx]; call, mov rcx,[rcx+28h]; call, mov
    // rcx,[rcx+30h]; call, mov r8d,[r8]; call.
    private static readonly byte[] EquipmentRead = [0x49, 0x8B, 0x86], ArmyRead = [0x48, 0x8B, 0x81];
    private static readonly byte[] AfterAdd = [0x48, 0x03, 0xD8, 0xE8], StoreCount = [0x89, 0x74, 0x24, 0x20, 0xE8], R8Rbx = [0x4C, 0x8B, 0xC3, 0xE8], EdxDx = [0x8B, 0x12, 0xE8];
    private static readonly byte[] Side28 = [0x48, 0x8B, 0x49, 0x28, 0xE8], Side30 = [0x48, 0x8B, 0x49, 0x30, 0xE8], R8Type = [0x45, 0x8B, 0x00, 0xE8];
    // The loss's: imul rdx,[..] the coefficient. The draw's: mov r9d,[..] the counter, mov ecx,[..] the seed, mov [..],r9d
    // the counter again, cmp byte [..],0 a flag.
    private static readonly byte[] LossMultiply = [0x48, 0x0F, 0xAF, 0x15];
    private static readonly byte[] CountRead = [0x44, 0x8B, 0x0D], SeedRead = [0x8B, 0x0D], CountStore = [0x44, 0x89, 0x0D], ComparedZero = [0x80, 0x3D];

    /// <summary>Where <paramref name="opcode"/> next is in [<paramref name="from"/>, <paramref name="to"/>): right after it.</summary>
    private static nint After(nint from, nint to, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + opcode.Length <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length;
        throw new InvalidOperationException($"the army's attrition does not contain {Convert.ToHexString(opcode)}");
    }

    /// <summary>The function called right after <paramref name="from"/> by the first <paramref name="opcode"/>, and where that call ends.</summary>
    private static (nint Target, nint Next) Call(nint from, nint to, byte[] opcode)
    {
        var at = After(from, to, opcode);
        return (Global(at), at + 4);
    }

    /// <summary>The first read of the form <paramref name="opcode"/> with a displacement in [<paramref name="least"/>, <paramref name="most"/>): where it is and the displacement.</summary>
    private static (nint At, int Displacement) Displacement(nint from, nint to, byte[] opcode, int least, int most)
    {
        for (var at = from; at < to;)
        {
            at = After(at, to, opcode);
            var displacement = *(int*)at;
            if (displacement >= least && displacement <= most) return (at, displacement);
        }
        throw new InvalidOperationException($"the army's attrition does not read a reliability ({Convert.ToHexString(opcode)})");
    }

    private static void Expect(nint at, byte[] opcode, string what)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode)) throw new InvalidOperationException(what);
    }

    /// <summary>The global a rip-relative displacement at <paramref name="at"/> names, four bytes ending the instruction.</summary>
    private static nint Global(nint at) => at + 4 + *(int*)at;

    /// <summary>The byte a compare with a rip-relative displacement at <paramref name="at"/> names, the immediate after it.</summary>
    private static nint Flag(nint at) => at + 5 + *(int*)at;
}
