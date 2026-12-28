using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using System.Runtime.Intrinsics.X86;

namespace Performance;

/// <summary>
/// A reinforcement handler's hourly update: the game's own steps in the game's order, without the debug checks
/// around them, and the requests coming next brought into the cache early. The owner is asked whether it may
/// update; each equipment request waits for its hour, takes an hour's share of its duration, is delivered when its
/// time is come and is let go of once nothing more is wanted; then the unit's manpower is seen to, and the
/// upgrades in progress are delivered in turn. A unit short of no manpower skips the manpower step (and the whole
/// update while it has neither a request nor an upgrade) where the game's code shows the pool as it is read here;
/// with an assert on, the game's own code runs. What the detour calls and reads is taken from the game's code.
/// </summary>
internal sealed unsafe class Reinforcement
{
    [Function(CallingConventions.Microsoft)] internal delegate void HourlyFn(nint self);

    /// <summary>What the game's code shows the hourly update reads and calls.</summary>
    internal readonly record struct Layout(
        nint CanUpdate, nint Country, nint Logistics, nint Equipment, nint CheckEmpty, nint OnEmpty, nint Manpower, nint DeliverUpgrade,
        nint Ratio, nint DeliverLogistics, nint DeliverUnit, nint Reset, nint Assert, nint GameState, nint MaxDuration, nint Step,
        bool ManpowerSkip);

    private static Layout _l;
    private IHook<HourlyFn>? _hook;

    // The game's functions, as the detour calls them.
    private static delegate* unmanaged<nint, byte> _canUpdate;
    private static delegate* unmanaged<nint, nint> _country, _logistics;
    private static delegate* unmanaged<nint, int> _checkEmpty;
    private static delegate* unmanaged<nint, void> _manpower;
    private static delegate* unmanaged<nint, nint, void> _onEmpty, _deliverLogistics;
    private static delegate* unmanaged<nint, nint, byte, void> _deliverUpgrade, _deliverUnit;
    private static delegate* unmanaged<nint, byte, void> _reset;
    private static delegate* unmanaged<nint, long*, nint, nint> _ratio;

    internal void Install(Logger log) => Part.Try(log, "the reinforcement handlers' hourly update", () =>
    {
        var at = Sig.Find(Signatures.ReinforcementHourlyUpdate);
        _l = Read(at);
        _canUpdate = (delegate* unmanaged<nint, byte>)_l.CanUpdate;
        _country = (delegate* unmanaged<nint, nint>)_l.Country;
        _logistics = (delegate* unmanaged<nint, nint>)_l.Logistics;
        _checkEmpty = (delegate* unmanaged<nint, int>)_l.CheckEmpty;
        _onEmpty = (delegate* unmanaged<nint, nint, void>)_l.OnEmpty;
        _manpower = (delegate* unmanaged<nint, void>)_l.Manpower;
        _deliverUpgrade = (delegate* unmanaged<nint, nint, byte, void>)_l.DeliverUpgrade;
        _ratio = (delegate* unmanaged<nint, long*, nint, nint>)_l.Ratio;
        _deliverLogistics = (delegate* unmanaged<nint, nint, void>)_l.DeliverLogistics;
        _deliverUnit = (delegate* unmanaged<nint, nint, byte, void>)_l.DeliverUnit;
        _reset = (delegate* unmanaged<nint, byte, void>)_l.Reset;
        _hook = Patches.Hook<HourlyFn>(at, Update);
    });

    private void Update(nint self)
    {
        var l = _l;
        if (*(byte*)l.Assert != 0)
        {
            _hook!.OriginalFunction(self);
            return;
        }

        var handler = self + 0x10;
        var requests = *(int*)(self + 0x44);
        // Nothing to do and no manpower missing: the game's own steps would change nothing.
        if (requests == 0 && *(int*)(self + 0xC4) == 0 && l.ManpowerSkip && NoManpowerDeficit(*(nint*)(handler + 0x20))) return;
        if (_canUpdate(*(nint*)(self + 8)) == 0) return;

        byte delivered = 0;
        if (requests != 0)
        {
            var list = handler + 0x28;
            var count = *(int*)(list + 0x0C);
            var items = *(nint**)list;
            if (count > 0 && items != null && items[0] != 0)
            {
                Prefetch(items[0]);
                Prefetch(items[0] + 0x40);
                Prefetch(items[0] + 0x80);
            }

            var step = *(long*)l.Step;
            var unit = *(nint*)(handler + 0x20);
            var duration = Duration(*(long*)(unit + 0x48), *(long*)l.MaxDuration);
            var tick = *(int*)(*(nint*)l.GameState + 0x468);
            nint logistics = 0;

            for (var i = 0; i < count; i++)
            {
                items = *(nint**)list;
                if (i + 1 < count && items[i + 1] != 0)
                {
                    Prefetch(items[i + 1] + 0x80);
                    if (*(nint*)(items[i + 1] + 0x80) != 0) Prefetch(*(nint*)(items[i + 1] + 0x80));
                }
                if (i + 2 < count && items[i + 2] != 0)
                {
                    Prefetch(items[i + 2]);
                    Prefetch(items[i + 2] + 0x40);
                    Prefetch(items[i + 2] + 0x80);
                }

                var request = items[i];
                var remove = request == 0;
                if (request != 0)
                {
                    var state = *(int*)(request + 0x20);
                    if (state == 0)
                    {
                        // Its hour come, a request with something gathered of what is wanted begins.
                        if (tick >= *(int*)(request + 0xA0) && Gathered(request) > 0 && Wanted(request) > 0)
                        {
                            long ratio = 0;
                            _ratio(request + 0x38, &ratio, request + 0x78);
                            if (ratio > 0) *(int*)(request + 0x20) = 1;
                        }
                    }
                    else if (state == 1)
                    {
                        // Under way: an hour's share is added, and at its duration the request is ready.
                        *(long*)(request + 0x30) = duration;
                        var progress = *(long*)(request + 0x28) + step;
                        if (progress >= duration)
                        {
                            progress = duration;
                            *(int*)(request + 0x20) = 2;
                        }
                        *(long*)(request + 0x28) = progress;
                    }
                    else if (state == 2)
                    {
                        // Ready: the stockpile gives what was gathered, and the unit takes it.
                        if (logistics == 0) logistics = _logistics(_country(unit + 0x1D8));
                        _deliverLogistics(logistics, request + 0x38);
                        _deliverUnit(*(nint*)(handler + 0x20), request + 0x38, 0);
                        delivered = 1;
                        long ratio = 0;
                        if (Gathered(request) > 0 && Wanted(request) > 0) _ratio(request + 0x38, &ratio, request + 0x78);
                        // All of it gathered: the request is done. Else it starts over.
                        if (ratio >= 100000) remove = true;
                        else _reset(request, 0);
                    }

                    // A request nothing more is wanted by is let go of.
                    if (!remove && (Wanted(request) <= 0 || AllZero(*(nint*)(request + 0x80), Wanted(request)))) remove = true;
                }

                if (remove)
                {
                    // The last one takes its place and is looked at next; then it is destroyed.
                    items = *(nint**)list;
                    var size = *(int*)(list + 0x0C);
                    items[i] = items[size - 1];
                    if (size != 0) *(int*)(list + 0x0C) = size - 1;
                    i--;
                    count--;
                    if (request != 0) Destroy(request);
                }
            }

            // Nothing waiting and the unit's pool empty: the handler is done with the unit.
            if (*(int*)(handler + 0x34) == 0 && _checkEmpty(*(nint*)(handler + 0x20) + 0x3D0) <= 0)
                _onEmpty(*(nint*)(handler + 0x40), handler);
        }

        if (!l.ManpowerSkip || !NoManpowerDeficit(*(nint*)(handler + 0x20))) _manpower(handler);

        byte upgraded = 0;
        var upgrades = *(int*)(self + 0xC4);
        if (upgrades != 0)
        {
            var longest = *(long*)l.MaxDuration;
            var step = *(long*)l.Step;
            var upgradeDuration = Duration(*(long*)(*(nint*)(self + 0x90) + 0x48), longest);
            for (var index = upgrades - 1; index >= 0; index--)
            {
                var entries = *(nint**)(self + 0xB8);
                if (index >= 2) Prefetch(entries[index - 2]);
                var item = entries[index];
                var state = *(int*)(item + 8);
                if (state == 1)
                {
                    *(long*)(item + 0x18) = upgradeDuration;
                    var progress = *(long*)(item + 0x10) + step;
                    if (progress >= upgradeDuration)
                    {
                        progress = upgradeDuration;
                        *(int*)(item + 8) = 2;
                    }
                    *(long*)(item + 0x10) = progress;
                }
                else if (state == 2)
                {
                    upgraded = 1;
                    _deliverUpgrade(*(nint*)(self + 0x90), item + 0x20, 0);
                    entries = *(nint**)(self + 0xB8);
                    var size = *(int*)(self + 0xC4);
                    entries[index] = entries[size - 1];
                    if (size != 0) *(int*)(self + 0xC4) = size - 1;
                    Destroy(item);
                }
            }
        }

        // The owner is told that something arrived: its virtual function 0xB0.
        if (upgraded != 0 || delivered != 0)
        {
            var owner = *(nint*)(self + 8);
            ((delegate* unmanaged<nint, void>)(*(nint*)(*(nint*)owner + 0xB0)))(owner);
        }
    }

    /// <summary>How many entries a request has gathered (its pool at 0x38).</summary>
    private static int Gathered(nint request) => *(int*)(request + 0x4C);

    /// <summary>How many entries a request still wants (its pool at 0x78).</summary>
    private static int Wanted(nint request) => *(int*)(request + 0x8C);

    /// <summary>Destroys a request or an upgrade as the game does: its virtual function 0 with the flag 1.</summary>
    private static void Destroy(nint item) => ((delegate* unmanaged<nint, uint, void>)(*(nint*)item))(item, 1);

    private static void Prefetch(nint at)
    {
        if (at != 0) Sse.Prefetch0((void*)at);
    }

    /// <summary>
    /// A request's duration: the unit's (at 0x48), at least 100000, else at most the game's longest.
    /// </summary>
    internal static long Duration(long duration, long longest) => duration < 100000 ? 100000 : duration > longest ? longest : duration;

    /// <summary>
    /// Whether every entry of a pool of 16-byte entries (the amount at 8) is zero, as the game's own check has it:
    /// a pool with no entry is all zero.
    /// </summary>
    internal static bool AllZero(nint entries, int count)
    {
        for (var i = 0; i < count; i++)
            if (*(long*)(entries + i * 16L + 8) != 0) return false;
        return true;
    }

    /// <summary>
    /// Whether the unit's manpower pool (at 0x3D0) is short of nothing, as the game's manpower step works it out:
    /// with nothing wanted (the count at 0x3C), yes. With one entry wanted (the entries at 0x30, a tag and an amount
    /// 8 bytes apart), yes when the current amount of its tag (the entries at 0x10, the count at 0x1C; nothing there
    /// is 0, else the first entry's amount at 4 when its tag is the wanted one) is not below the wanted one. Anything
    /// else is the game's to say: no, so its own code runs.
    /// </summary>
    internal static bool NoManpowerDeficit(nint unit)
    {
        if (unit == 0) return false;
        var pool = unit + 0x3D0;
        var wanted = *(int*)(pool + 0x3C);
        if (wanted <= 0) return true;
        if (wanted != 1) return false;
        var entries = *(nint*)(pool + 0x30);
        if (entries == 0) return false;
        var (tag, amount) = (*(int*)entries, *(int*)(entries + 4));
        if (*(int*)(pool + 0x1C) <= 0) return amount <= 0;
        var current = *(nint*)(pool + 0x10);
        return current != 0 && *(int*)current == tag && unchecked(amount - *(int*)(current + 4)) <= 0;
    }

    /// <summary>
    /// What the hourly update at <paramref name="at"/> reads and calls, from its first 0x240 bytes: the longest
    /// duration and the hour's step (two globals), its eight calls in order (whether the owner may update, the
    /// unit's country, the country's stockpile, the equipment requests, whether the unit's pool is empty, the
    /// handler's leaving, the manpower, an upgrade's delivery), and where everything else it reads lies. The
    /// equipment requests' function (its first 0x340 bytes) names the assert's flag, the game state's slot, the
    /// four functions it calls (the ratio of the gathered to the wanted pool, the stockpile's and the unit's
    /// deliveries, a request's reset) and the check of a pool that is all zero, and the ratio's own code where each
    /// pool keeps its count. And whether the manpower's code shows the pool as the skip reads it.
    /// </summary>
    internal static Layout Read(nint at)
    {
        // The functions are laid out in parts the exception table splits: their code is read by its extent.
        const int Extent = 0x240, Requests = 0x340;
        var (begin, end) = (at, at + Extent);
        var maxDuration = Global(After(begin, end, Compared));
        if (Global(After(begin, end, Capped)) != maxDuration)
            throw new InvalidOperationException("the reinforcement's duration is not capped by the longest one it is compared with");
        var step = Global(After(begin, end, Step));
        _ = After(begin, end, Unit);                      // the unit and its duration
        _ = After(begin, end, List);                      // the requests' list
        var (canUpdate, afterCanUpdate) = Call(begin, end, CallOwner);
        var (country, afterCountry) = Call(afterCanUpdate, end, CallTag);
        var (logistics, afterLogistics) = Call(afterCountry, end, CallCountry);
        var (equipment, afterEquipment) = Call(afterLogistics, end, CallRequests);
        _ = After(begin, end, Waiting);                   // nothing waiting is asked before the pool is
        var (checkEmpty, afterCheck) = Call(afterEquipment, end, CallPool);
        var (onEmpty, afterEmpty) = Call(afterCheck, end, CallLeaving);
        var (manpower, afterManpower) = Call(afterEmpty, end, CallUpdate);
        _ = After(afterManpower, end, Upgrades);          // the upgrades' count
        _ = After(afterManpower, end, UpgradeUnit);       // their unit and its duration
        if (Global(After(afterManpower, end, UpgradeStep)) != step)
            throw new InvalidOperationException("an upgrade's hour is not the requests' step");
        var (deliverUpgrade, afterDelivery) = Call(afterManpower, end, CallDelivery);
        _ = After(afterDelivery, end, Owner);             // the owner is told through its virtual function 0xB0

        var (requestBegin, requestEnd) = (equipment, equipment + Requests);
        var assert = Global(After(requestBegin, requestEnd, ComparedFlag));
        var stateSlot = After(requestBegin, requestEnd, StateSlot);
        Expect(stateSlot + 4, Tick, "the equipment requests do not wait for the game state's hour");
        var gameState = Global(stateSlot);
        _ = After(requestBegin, requestEnd, State);       // a request's state
        _ = After(requestBegin, requestEnd, UnderWay);    // under way: its duration, and its progress the step is added to
        _ = After(requestBegin, requestEnd, Ready);
        var (ratio, afterRatio) = Call(requestBegin, requestEnd, CallRatio);
        var (deliverLogistics, afterStockpile) = Call(afterRatio, requestEnd, CallStockpile);
        var (deliverUnit, afterUnit) = Call(afterStockpile, requestEnd, CallUnit);
        var (again, afterAgain) = Call(afterUnit, requestEnd, CallRatioAgain);
        if (again != ratio) throw new InvalidOperationException("the ratio after a delivery is not the ratio before");
        Expect(After(afterAgain, requestEnd, Whole), [0x7D], "a request that gathered a whole is not let go of");
        var (reset, afterReset) = Call(afterAgain, requestEnd, CallReset);
        var (allZero, _) = Call(afterReset, requestEnd, CallWanted);
        Expect(allZero, PoolCheck, "a pool that is all zero is not found as the detour finds it");
        _ = After(ratio, ratio + 0x50, WantedCount);
        _ = After(ratio, ratio + 0x50, GatheredCount);
        _ = After(afterReset, requestEnd, Swapped);       // the last request takes a removed one's place, then it is destroyed

        return new Layout(canUpdate, country, logistics, equipment, checkEmpty, onEmpty, manpower, deliverUpgrade,
            ratio, deliverLogistics, deliverUnit, reset, assert, gameState, maxDuration, step, ManpowerSkip(manpower));
    }

    // The update's own code: mov rcx,[rdi+20h]; mov rbx,[rcx+48h] the unit and its duration; cmp rbx,[..] and cmovg
    // rbx,[..] the longest one; lea rdx,[rdi+28h] the list; mov r8,[..] and mov rax,[..] the step (the second after
    // mov [rdi+18h],rax of an upgrade); cmp dword [rdi+34h],0 nothing waiting; mov ecx,[rsi+0C4h]; xor r14b,r14b; test
    // ecx,ecx the upgrades; mov rbx,[rsi+90h]; mov [rsp+90h],rbp; mov rbx,[rbx+48h] their unit and its duration; mov
    // rcx,[rcx+8]; call (whether the owner may update), add rcx,1D8h; call (the unit's country), mov rcx,rax; call
    // (the stockpile), movaps [rsp+40h],xmm0; call (the requests), mov rcx,[rdi+20h]; add rcx,3D0h; call (the pool),
    // mov rcx,[rdi+40h]; mov rdx,rdi; call (the leaving), mov rcx,rdi; call (the manpower), lea rdx,[rdi+20h]; xor
    // r8d,r8d; mov r14b,1; call (an upgrade's delivery), mov rcx,[rsi+8]; mov rax,[rcx]; add rsp,70h; pop rsi; jmp
    // [rax+0B0h] the owner told.
    private static readonly byte[] Unit = [0x48, 0x8B, 0x4F, 0x20, 0x48, 0x8B, 0x59, 0x48], List = [0x48, 0x8D, 0x57, 0x28];
    private static readonly byte[] Compared = [0x48, 0x3B, 0x1D], Capped = [0x48, 0x0F, 0x4F, 0x1D];
    private static readonly byte[] Step = [0x4C, 0x8B, 0x05], UpgradeStep = [0x48, 0x89, 0x47, 0x18, 0x48, 0x8B, 0x05];
    private static readonly byte[] Waiting = [0x83, 0x7F, 0x34, 0x00];
    private static readonly byte[] Upgrades = [0x8B, 0x8E, 0xC4, 0x00, 0x00, 0x00, 0x45, 0x32, 0xF6, 0x85, 0xC9];
    private static readonly byte[] UpgradeUnit = [0x48, 0x8B, 0x9E, 0x90, 0x00, 0x00, 0x00, 0x48, 0x89, 0xAC, 0x24, 0x90, 0x00, 0x00, 0x00, 0x48, 0x8B, 0x5B, 0x48];
    private static readonly byte[] Owner = [0x48, 0x8B, 0x4E, 0x08, 0x48, 0x8B, 0x01, 0x48, 0x83, 0xC4, 0x70, 0x5E, 0x48, 0xFF, 0xA0, 0xB0, 0x00, 0x00, 0x00];
    private static readonly byte[] CallOwner = [0x48, 0x8B, 0x49, 0x08, 0xE8], CallTag = [0x48, 0x81, 0xC1, 0xD8, 0x01, 0x00, 0x00, 0xE8], CallCountry = [0x48, 0x8B, 0xC8, 0xE8];
    private static readonly byte[] CallRequests = [0x0F, 0x29, 0x44, 0x24, 0x40, 0xE8], CallPool = [0x48, 0x8B, 0x4F, 0x20, 0x48, 0x81, 0xC1, 0xD0, 0x03, 0x00, 0x00, 0xE8];
    private static readonly byte[] CallLeaving = [0x48, 0x8B, 0x4F, 0x40, 0x48, 0x8B, 0xD7, 0xE8], CallUpdate = [0x48, 0x8B, 0xCF, 0xE8];
    private static readonly byte[] CallDelivery = [0x48, 0x8D, 0x57, 0x20, 0x45, 0x33, 0xC0, 0x41, 0xB6, 0x01, 0xE8];
    // The requests': mov eax,[rsi+20h]; test eax,eax a request's state; cmp [..],al the assert's flag; mov rax,[..]
    // the game state, then mov ecx,[rsi+0A0h]; cmp [rax+468h],ecx its hour against the request's; cmp rbx,rcx; mov
    // rax,rbx; cmovl rax,rcx; mov [rsi+30h],rax; add [rsi+28h],rdi under way; mov dword [rsi+20h],2 ready; lea
    // rcx,[rsi+38h]; lea r8,[rsi+78h]; lea rdx,[rsp+30h]; call (the ratio), lea rdx,[rsi+38h]; call (the stockpile),
    // mov rcx,[rcx+20h]; call (the unit), lea rcx,[rsi+38h]; mov byte [rax],1; call (the ratio again), cmp qword
    // [rsp+38h],186A0h a whole, xor edx,edx; mov rcx,rsi; call (the reset), lea rcx,[rsi+78h]; call (the pool that
    // is all zero), then movsxd rax,[r12+0Ch]; mov rdx,[r12]; mov rcx,[rdx+rax*8-8]; mov [r14+rdx],rcx swapped.
    private static readonly byte[] State = [0x8B, 0x46, 0x20, 0x85, 0xC0], ComparedFlag = [0x38, 0x05], StateSlot = [0x48, 0x8B, 0x05];
    private static readonly byte[] Tick = [0x8B, 0x8E, 0xA0, 0x00, 0x00, 0x00, 0x39, 0x88, 0x68, 0x04, 0x00, 0x00];
    private static readonly byte[] UnderWay = [0x48, 0x3B, 0xD9, 0x48, 0x8B, 0xC3, 0x48, 0x0F, 0x4C, 0xC1, 0x48, 0x89, 0x46, 0x30, 0x48, 0x01, 0x7E, 0x28];
    private static readonly byte[] Ready = [0xC7, 0x46, 0x20, 0x02, 0x00, 0x00, 0x00];
    private static readonly byte[] CallRatio = [0x48, 0x8D, 0x4E, 0x38, 0x4C, 0x8D, 0x46, 0x78, 0x48, 0x8D, 0x54, 0x24, 0x30, 0xE8];
    private static readonly byte[] CallStockpile = [0x48, 0x8D, 0x56, 0x38, 0xE8], CallUnit = [0x48, 0x8B, 0x49, 0x20, 0xE8];
    private static readonly byte[] CallRatioAgain = [0x48, 0x8D, 0x4E, 0x38, 0xC6, 0x00, 0x01, 0xE8], Whole = [0x48, 0x81, 0x7C, 0x24, 0x38, 0xA0, 0x86, 0x01, 0x00];
    private static readonly byte[] CallReset = [0x33, 0xD2, 0x48, 0x8B, 0xCE, 0xE8], CallWanted = [0x48, 0x8D, 0x4E, 0x78, 0xE8];
    private static readonly byte[] Swapped = [0x49, 0x63, 0x44, 0x24, 0x0C, 0x49, 0x8B, 0x14, 0x24, 0x48, 0x8B, 0x4C, 0xC2, 0xF8, 0x49, 0x89, 0x0C, 0x16];
    // The pool that is all zero: its count (at 0x14) of 16-byte entries (the pointer at 8, the amount at 8 of each),
    // none there being so.
    private static readonly byte[] PoolCheck = [0x48, 0x63, 0x41, 0x14, 0x85, 0xC0, 0x7E, 0x1F, 0x4C, 0x8B, 0xC0, 0x33, 0xD2, 0x48, 0x8B, 0x41, 0x08, 0x48, 0x83, 0xC0, 0x08, 0x48, 0x83, 0x38, 0x00, 0x75, 0x0F, 0x48, 0xFF, 0xC2, 0x48, 0x83, 0xC0, 0x10, 0x49, 0x3B, 0xD0, 0x7C, 0xEE, 0xB0, 0x01, 0xC3, 0x32, 0xC0, 0xC3];
    // The ratio's: movsxd rsi,[r8+14h] the wanted pool's count, movsxd r15,[rcx+14h] the gathered one's.
    private static readonly byte[] WantedCount = [0x49, 0x63, 0x70, 0x14], GatheredCount = [0x4C, 0x63, 0x79, 0x14];

    /// <summary>
    /// Whether the manpower at <paramref name="at"/> shows the pool the skip reads, from its first 0x240 bytes: the
    /// unit at the handler's 0x20 and its pool at 0x3D0, the wanted entries at 0x30 with their count at 0x3C, the
    /// shortfall as what the two pool getters give for the same pool (the second right after the first), and each
    /// getter taking the entries at one offset up to the count at another, 8 bytes apart, with the value at 4, and
    /// nothing there being 0.
    /// </summary>
    private static bool ManpowerSkip(nint at)
    {
        try
        {
            const int Extent = 0x240;
            var (begin, end) = (at, at + Extent);
            var unit = After(begin, end, Pool);
            _ = After(unit, end, WantedTotal);
            _ = After(unit, end, WantedEntries);
            var (wanted, afterWanted) = Call(begin, end, CallWantedAmount);
            var (current, afterCurrent) = Call(afterWanted, end, CallWantedAmount);
            Expect(afterCurrent, Shortfall, "the manpower's shortfall is not the wanted less the current");
            Getter(wanted, 0x30, 0x3C);
            Getter(current, 0x10, 0x1C);
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    // The manpower's: mov rcx,[rcx+20h]; lea r13,[rcx+3D0h] the unit's pool; cmp [r13+3Ch],r15d the wanted's count;
    // mov rcx,[r13+30h] the wanted's entries; lea rcx,[rbx+3D0h]; call a pool's amount, twice; sub edi,eax.
    private static readonly byte[] Pool = [0x48, 0x8B, 0x49, 0x20, 0x4C, 0x8D, 0xA9, 0xD0, 0x03, 0x00, 0x00];
    private static readonly byte[] WantedTotal = [0x45, 0x39, 0x7D, 0x3C], WantedEntries = [0x49, 0x8B, 0x4D, 0x30];
    private static readonly byte[] CallWantedAmount = [0x48, 0x8D, 0x8B, 0xD0, 0x03, 0x00, 0x00, 0xE8], Shortfall = [0x2B, 0xF8];

    /// <summary>
    /// A pool getter at <paramref name="at"/>: mov rdi,[rsi+<paramref name="entries"/>], movsxd rcx,[rsi+<paramref name="count"/>]
    /// and lea rsi,[rdi+rcx*8] walk the entries; an empty pool jumps to xor eax,eax, a found one reads its value at 4.
    /// </summary>
    private static void Getter(nint at, byte entries, byte count)
    {
        var walk = After(at, at + 0x40, [0x48, 0x8B, 0x7E, entries, 0x48, 0x63, 0x4E, count, 0x48, 0x8D, 0x34, 0xCF, 0x48, 0x3B, 0xFE]);
        Expect(walk, [0x74], "a pool's amount does not let an empty pool go");
        Expect(walk + 2 + *(sbyte*)(walk + 1), [0x33, 0xC0], "an empty pool's amount is not 0");
        _ = After(walk, at + 0x90, [0x8B, 0x47, 0x04]);
    }

    /// <summary>Where <paramref name="opcode"/> next is in [<paramref name="from"/>, <paramref name="to"/>): right after it.</summary>
    private static nint After(nint from, nint to, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + opcode.Length <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length;
        throw new InvalidOperationException($"the reinforcement handler's hourly update does not contain {Convert.ToHexString(opcode)}");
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
