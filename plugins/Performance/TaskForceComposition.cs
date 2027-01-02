using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A task force's composition, its entries of 16 bytes (a role, a sub-role with 0 for any of the role, the sub-role one
/// subtracting from the entry must have with -1 for any, and a count) in an array at +8 of the composition with its
/// count at +0x14: the game's three steps over it done on the stack while at most 64 entries are involved, without
/// the array the game allocates and frees for each. The subtraction of one composition from another (0x1A26A90: an
/// entry takes up to what it wants from each of the same role its rule lets, and what is left makes the result); a
/// mission's check of whether its task force's current composition has anything left once the wanted one is subtracted
/// (0x1043280: nothing left is the game's own empty answer, without the result made); and the search for the task
/// forces to reinforce a source from (0x103A850: each candidate's missing composition, its wanted one less its current
/// one, against the source's available one, as the game's overlap and emptiness test have it, the entries of sub-role
/// 0 that stand for any of their role included). With an assert on, the game's own search runs. What the detours call
/// and read is taken from the game's code.
/// </summary>
internal sealed unsafe class TaskForceComposition
{
    [Function(CallingConventions.Microsoft)] internal delegate nint SubtractFn(nint lhs, nint outComp, nint rhs);
    [Function(CallingConventions.Microsoft)] internal delegate void CheckFn(nint mission);
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint outArr, nint fleets, nint srcTf);

    /// <summary>
    /// What the game's code shows the three functions call and read: an array's initialisation, the composition's
    /// vtable and its sorted emplace (the subtraction); the task force's holder of compositions and the emptiness test;
    /// a fleet's being disabled and its task forces, a task force's reinforcing on its own and its orders, the overlap
    /// of a missing composition with an available one, and the assert's flag (the search), with the factor an array
    /// of pointers grows by.
    /// </summary>
    internal readonly record struct Layout(
        nint ArrayInit, nint VTable, nint Emplace, nint Holder, nint IsEmpty, nint FleetDisabled, nint FleetTaskForces, nint AutoReinforce,
        nint Orders, nint Overlap, nint Assert, float Growth);

    /// <summary>What the search's code shows, before it is held against the other two functions'.</summary>
    internal readonly record struct Found(
        nint ArrayInit, nint Holder, nint FleetDisabled, nint FleetTaskForces, nint Assert, nint AutoReinforce, nint Orders, nint Overlap, nint IsEmpty, float Growth);

    /// <summary>An entry of a composition: its role, its sub-role (0: any of the role), the sub-role one subtracting from it must have (-1: any), and its count.</summary>
    internal struct Entry
    {
        public int Role, Sub, Rule, Count;
    }

    private const int Stack = 64;
    // An array of pointers (0x18 bytes): the pointers at 0, the capacity at 8 and the size at 0xC (as ints), the allocator at 0x10.
    private const int Data = 0, Capacity = 8, Size = 0xC, Allocator = 0x10;
    // A composition (0x68 bytes): its vtable at 0, the array of entries at 8 (the count at 0x14 of the composition) and three more arrays at 0x20, 0x38 and 0x50.
    private const int Array = 0x08, Count = 0x14;
    private const int Composition = 0x68;
    // A task force's holder of compositions: the wanted one at 8 and the current one at 0x70 (a source's available one is read there too). A mission's task force at 8 and the int at 0x4A4 of a task force; a task force's kind at 0x374.
    private const int Wanted = 0x08, Current = 0x70, MissionTaskForce = 8, TaskForceState = 0x4A4, Kind = 0x374;

    private static readonly int[] Arrays = [0x08, 0x20, 0x38, 0x50], Freed = [0x50, 0x38, 0x20, 0x08];

    private Layout _l;
    private IHook<SubtractFn>? _subtractHook;
    private IHook<CheckFn>? _checkHook;
    private IHook<FindFn>? _findHook;

    // The game's functions, as the detours call them.
    private static delegate* unmanaged<nint, void> _arrayInit;
    private static delegate* unmanaged<nint, Entry*, int*, int*> _emplace;
    private static delegate* unmanaged<nint, nint> _holder, _fleetTaskForces, _orders;
    private static delegate* unmanaged<nint, byte> _isEmpty, _fleetDisabled, _autoReinforce;
    private static delegate* unmanaged<nint, nint, nint, nint> _overlap;

    internal void Install(Logger log) => Part.Try(log, "the task forces' compositions", () =>
    {
        var (subtract, check, find) = (Sig.Find(Signatures.TfCompositionSubtract), Sig.Find(Signatures.TfMissionCheck), Sig.Find(Signatures.TfReinforcementSearch));
        var (a, b, c) = (Sig.Function(subtract), Sig.Function(check), Sig.Function(find));
        _l = Read(Image.Game, (subtract, a.Begin, a.End), (check, b.Begin, b.End), (find, c.Begin, c.End));
        _arrayInit = (delegate* unmanaged<nint, void>)_l.ArrayInit;
        _emplace = (delegate* unmanaged<nint, Entry*, int*, int*>)_l.Emplace;
        _holder = (delegate* unmanaged<nint, nint>)_l.Holder;
        _isEmpty = (delegate* unmanaged<nint, byte>)_l.IsEmpty;
        _fleetDisabled = (delegate* unmanaged<nint, byte>)_l.FleetDisabled;
        _fleetTaskForces = (delegate* unmanaged<nint, nint>)_l.FleetTaskForces;
        _autoReinforce = (delegate* unmanaged<nint, byte>)_l.AutoReinforce;
        _orders = (delegate* unmanaged<nint, nint>)_l.Orders;
        _overlap = (delegate* unmanaged<nint, nint, nint, nint>)_l.Overlap;
        _subtractHook = Patches.Hook<SubtractFn>(a.Begin, Subtract);
        _checkHook = Patches.Hook<CheckFn>(b.Begin, Check);
        _findHook = Patches.Hook<FindFn>(c.Begin, Find);
    });

    private nint Subtract(nint lhs, nint outComp, nint rhs)
    {
        var count = *(int*)(lhs + Count);
        if (count > Stack) return _subtractHook!.OriginalFunction(lhs, outComp, rhs);
        Span<Entry> kept = stackalloc Entry[Stack];
        kept = kept[..count];
        if (count > 0)
        {
            Entries(lhs).CopyTo(kept);
            SubtractInPlace(kept, Entries(rhs));
        }
        // The result as the game makes it: the composition's vtable, its four arrays, and each entry left with a count sorted in.
        *(nint*)outComp = _l.VTable;
        foreach (var array in Arrays) _arrayInit(outComp + array);
        for (var i = 0; i < count; i++)
        {
            var left = kept[i].Count;
            if (left <= 0) continue;
            int zero = 0;
            var entry = kept[i];
            *_emplace(outComp + Array, &entry, &zero) = left;
        }
        return outComp;
    }

    private void Check(nint mission)
    {
        var taskForce = *(nint*)(mission + MissionTaskForce);
        if (*(int*)(taskForce + TaskForceState) != 0) return;
        var holder = _holder(taskForce);
        var current = Entries(holder + Current);
        if (current.Length <= Stack && !AnyRemaining(current, Entries(holder + Wanted))) return;
        _checkHook!.OriginalFunction(mission);
    }

    private nint Find(nint outArr, nint fleets, nint srcTf)
    {
        if (*(byte*)_l.Assert != 0) return _findHook!.OriginalFunction(outArr, fleets, srcTf);
        _arrayInit(outArr);
        var availableAt = _holder(srcTf) + Current;
        var available = Entries(availableAt);
        var list = *(nint**)fleets;
        var fleetCount = *(int*)(fleets + Size);
        // A composition of the stack for the game's own overlap, when a candidate wants more than the stack keeps.
        byte* temporary = stackalloc byte[Composition];
        for (var f = 0; f < fleetCount; f++)
        {
            var fleet = list[f];
            if (_fleetDisabled(fleet) != 0) continue;
            var array = _fleetTaskForces(fleet);
            var taskForces = *(nint*)array;
            var count = *(int*)(array + Size);
            for (var t = 0; t < count; t++)
            {
                var taskForce = ((nint*)taskForces)[t];
                // Not the source itself, not of kind 8, reinforcing on its own, and without orders.
                if (taskForce == srcTf || *(int*)(taskForce + Kind) == 8 || _autoReinforce(taskForce) == 0 || *(int*)(_orders(taskForce) + Size) != 0) continue;
                var holder = _holder(taskForce);
                var wanted = Entries(holder + Wanted);
                bool overlap;
                if (wanted.Length <= Stack) overlap = MissingOverlap(wanted, Entries(holder + Current), available);
                else
                {
                    // Too many to keep on the stack: the game's own overlap into a composition of the stack, asked whether it is empty and then freed of its arrays.
                    new Span<byte>(temporary, Composition).Clear();
                    _overlap(holder, (nint)temporary, availableAt);
                    overlap = _isEmpty((nint)temporary) == 0;
                    Destroy((nint)temporary);
                }
                if (overlap) Push(outArr, taskForce);
            }
        }
        return outArr;
    }

    /// <summary>The composition's entries as they are: none when its count is not above 0 or its array is gone.</summary>
    private static ReadOnlySpan<Entry> Entries(nint composition)
    {
        var count = *(int*)(composition + Count);
        var data = *(nint*)(composition + Data);
        return count > 0 && data != 0 ? new ReadOnlySpan<Entry>((void*)data, count) : [];
    }

    /// <summary>
    /// Each of <paramref name="rhs"/>'s entries subtracted from <paramref name="lhs"/>'s in place, as the game does it:
    /// an entry takes from every one of the same role whose sub-role its rule lets (-1: any; else that one) and its own
    /// sub-role meets (0: any; else the same, when the other one is not 0 too), up to what it still wants of what that
    /// one has, and stops once it has all it wants.
    /// </summary>
    internal static void SubtractInPlace(Span<Entry> lhs, ReadOnlySpan<Entry> rhs)
    {
        foreach (ref readonly var r in rhs)
        {
            var taken = 0;
            foreach (ref var s in lhs)
            {
                if (r.Role != s.Role) continue;
                if (r.Rule != -1 && s.Sub != r.Rule) continue;
                if (r.Sub != 0 && s.Sub != 0 && r.Sub != s.Sub) continue;
                var left = Math.Min(s.Count, r.Count - taken);
                s.Count -= left;
                taken += left;
                if (taken >= r.Count) break;
            }
        }
    }

    /// <summary>
    /// Whether anything of <paramref name="lhs"/> (at most 64 entries) is left once <paramref name="rhs"/> is
    /// subtracted from it: the game's own answer from an empty result.
    /// </summary>
    internal static bool AnyRemaining(ReadOnlySpan<Entry> lhs, ReadOnlySpan<Entry> rhs)
    {
        if (lhs.Length <= 0) return false;
        if (lhs.Length > Stack) throw new ArgumentOutOfRangeException(nameof(lhs), "more entries than the stack keeps");
        Span<Entry> kept = stackalloc Entry[Stack];
        kept = kept[..lhs.Length];
        lhs.CopyTo(kept);
        SubtractInPlace(kept, rhs);
        foreach (ref var entry in kept)
            if (entry.Count > 0) return true;
        return false;
    }

    /// <summary>
    /// Whether a task force whose wanted composition is <paramref name="desired"/> (at most 64 entries) and whose
    /// current one is <paramref name="current"/> has anything missing that the source's available one
    /// <paramref name="avail"/> covers, as the game's overlap followed by its emptiness test answers: the missing
    /// entries (wanted less current) and the available ones are walked in order of role and sub-role. An entry of
    /// sub-role 0 that the walk passes is remembered as standing for any of its role, and an available entry of that
    /// role covers as many of it as it has. The same role and sub-role: covered when the available count is not below
    /// the missing one (and not 0), or when it is below it; an available entry passed by covers a remembered one.
    /// What is remembered is covered after the walk too, by the available entries of its role that follow.
    /// </summary>
    internal static bool MissingOverlap(ReadOnlySpan<Entry> desired, ReadOnlySpan<Entry> current, ReadOnlySpan<Entry> avail)
    {
        if (desired.Length <= 0 || avail.Length <= 0) return false;
        if (desired.Length > Stack) throw new ArgumentOutOfRangeException(nameof(desired), "more entries than the stack keeps");
        Span<Entry> kept = stackalloc Entry[Stack];
        kept = kept[..desired.Length];
        desired.CopyTo(kept);
        SubtractInPlace(kept, current);
        var missing = 0;
        for (var i = 0; i < kept.Length; i++)
            if (kept[i].Count > 0) kept[missing++] = kept[i];
        if (missing == 0) return false;
        kept = kept[..missing];

        var wild = 0;
        var role = -1;
        var m = 0;
        var a = 0;
        while (m < kept.Length && a < avail.Length)
        {
            var want = kept[m];
            var have = avail[a];
            if (want.Role != have.Role ? want.Role < have.Role : want.Sub < have.Sub)
            {
                if (want.Sub == 0) (wild, role) = (want.Count, want.Role);
                m++;
            }
            else if (have.Role != want.Role ? have.Role < want.Role : have.Sub < want.Sub)
            {
                if (wild > 0 && have.Role == role)
                {
                    var taken = Math.Min(wild, have.Count);
                    if (taken != 0) return true;
                    wild -= taken;
                }
                a++;
            }
            else
            {
                // The same role and sub-role: covered when the available count is not below the missing one and not 0, or when it is below it.
                if (want.Count >= have.Count) { if (have.Count != 0) return true; }
                else return true;
                a++;
            }
        }
        for (; wild > 0 && role > 0 && a < avail.Length && avail[a].Role == role; a++)
        {
            var taken = Math.Min(wild, avail[a].Count);
            if (taken != 0) return true;
            wild -= taken;
        }
        return false;
    }

    /// <summary>
    /// A pointer put at the end of the game's array of pointers as the game puts it: grown <paramref name="growth"/>
    /// times through its allocator when full (at least by one), the old buffer copied and freed.
    /// </summary>
    private void Push(nint array, nint value)
    {
        var size = *(int*)(array + Size);
        var capacity = *(int*)(array + Capacity);
        if (size != capacity)
        {
            ((nint*)(*(nint*)array))[size] = value;
            *(int*)(array + Size) = size + 1;
            return;
        }
        var least = size + 1;
        var grown = (int)(capacity * _l.Growth);
        var fresh = least > grown ? least : grown;
        var allocator = *(nint*)(array + Allocator);
        var buffer = ((delegate* unmanaged<nint, nuint, nuint, nint>)(*(nint*)(*(nint*)allocator + 8)))(allocator, (nuint)(uint)fresh * 8, 8);
        ((nint*)buffer)[size] = value;
        var old = *(nint*)array;
        if (size > 0) Buffer.MemoryCopy((void*)old, (void*)buffer, (nuint)(uint)size * 8, (nuint)(uint)size * 8);
        *(int*)(array + Size) = 0;
        Free(allocator, old);
        *(nint*)array = buffer;
        *(int*)(array + Capacity) = fresh;
        *(int*)(array + Size) = size + 1;
    }

    /// <summary>A composition's four arrays freed of their buffers as the game frees a temporary one's, the last first.</summary>
    private static void Destroy(nint composition)
    {
        foreach (var array in Freed)
        {
            var at = composition + array;
            var data = *(nint*)at;
            if (data == 0) continue;
            *(int*)(at + Size) = 0;
            var allocator = *(nint*)(at + Allocator);
            Free(allocator, data);
            *(nint*)at = 0;
            *(int*)(at + Capacity) = 0;
        }
    }

    /// <summary>A buffer given back to the allocator the array holds (its virtual function 2).</summary>
    private static void Free(nint allocator, nint buffer) => ((delegate* unmanaged<nint, nint, void>)(*(nint*)(*(nint*)allocator + 0x10)))(allocator, buffer);

    /// <summary>
    /// What the three functions call and read: the subtraction at <paramref name="subtract"/> (in [<paramref name="a"/>])
    /// with its array's initialisation, the composition's vtable and its emplace; the check at <paramref name="check"/>
    /// (in [<paramref name="b"/>) with the holder and the emptiness test, calling that subtraction; the search at
    /// <paramref name="find"/> (in [<paramref name="c"/>]) with everything it calls. The three must share the functions they both call.
    /// </summary>
    internal static Layout Read(Image image, (nint At, nint Begin, nint End) subtract, (nint At, nint Begin, nint End) check, (nint At, nint Begin, nint End) find)
    {
        var (arrayInit, vtable, emplace) = ReadSubtract(subtract);
        var (holder, isEmpty) = ReadCheck(check, subtract.At);
        var found = ReadFind(find);
        if (!image.InData(vtable, 8) || !image.InData(found.Assert, 1))
            throw new InvalidOperationException("the task forces' compositions do not name their vtable and their assert's flag in the game's data");
        if (found.ArrayInit != arrayInit || found.Holder != holder || found.IsEmpty != isEmpty)
            throw new InvalidOperationException("the task forces' compositions are not handled by the same functions in the three places");
        return new Layout(arrayInit, vtable, emplace, holder, isEmpty, found.FleetDisabled, found.FleetTaskForces, found.AutoReinforce, found.Orders, found.Overlap, found.Assert, found.Growth);
    }

    /// <summary>
    /// The subtraction's: its head down to the initialisation of the array it copies into (the first call), the copy's
    /// call (the left side's count at 0x14 and pointers at 8), the right side's pointers and count, the rule and the
    /// taking in its loops, the vtable's address (lea rax,[rip+disp32]) and the four arrays of the result initialised
    /// by the same call, each entry left with a count emplaced (the result of the call written through) and the copy freed.
    /// </summary>
    private static (nint ArrayInit, nint VTable, nint Emplace) ReadSubtract((nint At, nint Begin, nint End) f)
    {
        var (at, end) = (f.At, f.End);
        var (arrayInit, afterInit) = Call(at, end, Head);
        var afterCopy = After(afterInit, end, Copy);
        var afterRight = After(afterCopy, end, Right);
        _ = After(afterRight, end, Rule);
        var afterTake = After(afterRight, end, Take);
        var afterVTable = After(afterTake, end, VTableRead);
        var vtable = Global(afterVTable);
        var (again, afterOut) = Call(afterVTable, end, OutFirst);
        if (again != arrayInit) throw new InvalidOperationException("the composition's subtraction does not initialise the result's first array with the call it began with");
        foreach (var array in OutOthers)
        {
            var (init, after) = Call(afterOut, end, array);
            if (init != arrayInit) throw new InvalidOperationException("the composition's subtraction does not initialise the result's arrays alike");
            afterOut = after;
        }
        afterOut = After(afterOut, end, Walk);
        afterOut = After(afterOut, end, Left);
        var (emplace, afterEmplace) = Call(afterOut, end, EmplaceCall);
        Expect(afterEmplace, Stored, "the composition's subtraction does not write the count left through the emplace's result");
        _ = After(afterEmplace, end, CopyFreed);
        return (arrayInit, vtable, emplace);
    }

    // The head: mov [rsp+8],rbx; mov [rsp+18h],rbp; mov [rsp+10h],rdx; push rsi; push rdi; push r12; push r14;
    // push r15; sub rsp,40h; mov rbx,rcx; xorps xmm0,xmm0; xor eax,eax; lea rcx,[rsp+28h]; movups [rsp+28h],xmm0;
    // mov [rsp+38h],rax; mov rdi,r8; mov r15,rdx; xor r12d,r12d; call (the array's initialisation). Then mov r9d,[rbx+14h];
    // lea rcx,[rsp+28h]; mov r8,[rbx+8]; mov edx,[rsp+34h]; call (the copy), mov r8,[rdi+8]; movsxd r11,[rdi+14h].
    private static readonly byte[] Head = [0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x6C, 0x24, 0x18, 0x48, 0x89, 0x54, 0x24, 0x10, 0x56, 0x57, 0x41, 0x54, 0x41, 0x56, 0x41, 0x57, 0x48, 0x83, 0xEC, 0x40, 0x48, 0x8B, 0xD9, 0x0F, 0x57, 0xC0, 0x33, 0xC0, 0x48, 0x8D, 0x4C, 0x24, 0x28, 0x0F, 0x11, 0x44, 0x24, 0x28, 0x48, 0x89, 0x44, 0x24, 0x38, 0x49, 0x8B, 0xF8, 0x4C, 0x8B, 0xFA, 0x45, 0x33, 0xE4, 0xE8];
    private static readonly byte[] Copy = [0x44, 0x8B, 0x4B, 0x14, 0x48, 0x8D, 0x4C, 0x24, 0x28, 0x4C, 0x8B, 0x43, 0x08, 0x8B, 0x54, 0x24, 0x34, 0xE8], Right = [0x4C, 0x8B, 0x47, 0x08, 0x4C, 0x63, 0x5F, 0x14];
    // The loops: each entry of the right side against each of the copy: cmp [r8],ecx (the role), the rule at +8 (-1: any)
    // against the sub-role at +4, and a sub-role that is not 0 against one that is not 0; then the count at +0Ch less
    // what was taken, the lesser one taken, and the end when all is taken.
    private static readonly byte[] Rule = [0x8B, 0x48, 0xFC, 0x41, 0x39, 0x08, 0x75, 0x3C, 0x41, 0x8B, 0x48, 0x08, 0x83, 0xF9, 0xFF, 0x74, 0x04, 0x39, 0x08, 0x75, 0x2F, 0x41, 0x8B, 0x48, 0x04, 0x85, 0xC9, 0x74, 0x0A, 0x8B, 0x10, 0x85, 0xD2, 0x74, 0x04, 0x3B, 0xCA, 0x75, 0x1D];
    private static readonly byte[] Take = [0x8B, 0x48, 0x08, 0x41, 0x8B, 0x50, 0x0C, 0x41, 0x2B, 0xD1, 0x3B, 0xCA, 0x0F, 0x4C, 0xD1, 0x2B, 0xCA, 0x44, 0x03, 0xCA, 0x89, 0x48, 0x08, 0x45, 0x3B, 0x48, 0x0C, 0x7D, 0x0D];
    // lea rax,[rip+disp32] the vtable; lea rcx,[r15+8]; mov [r15],rax; call, then lea rcx,[r15+20h/38h/50h]; call.
    private static readonly byte[] VTableRead = [0x48, 0x8D, 0x05], OutFirst = [0x49, 0x8D, 0x4F, 0x08, 0x49, 0x89, 0x07, 0xE8];
    private static readonly byte[][] OutOthers = [[0x49, 0x8D, 0x4F, 0x20, 0xE8], [0x49, 0x8D, 0x4F, 0x38, 0xE8], [0x49, 0x8D, 0x4F, 0x50, 0xE8]];
    // The entries left walked: movsxd rsi,ebx; mov rbx,r14; shl rsi,4; add rsi,r14; cmp r14,rsi; je, then for each: mov edi,[rbx+0Ch];
    // test edi,edi; jle, lea r8,[rsp+78h]; mov [rsp+78h],r12d; mov rdx,rbx; lea rcx,[r15+8]; call (the emplace); mov [rax],edi.
    private static readonly byte[] Walk = [0x48, 0x63, 0xF3, 0x49, 0x8B, 0xDE, 0x48, 0xC1, 0xE6, 0x04, 0x49, 0x03, 0xF6, 0x4C, 0x3B, 0xF6, 0x74];
    private static readonly byte[] Left = [0x8B, 0x7B, 0x0C, 0x85, 0xFF, 0x7E];
    private static readonly byte[] EmplaceCall = [0x4C, 0x8D, 0x44, 0x24, 0x78, 0x44, 0x89, 0x64, 0x24, 0x78, 0x48, 0x8B, 0xD3, 0x49, 0x8D, 0x4F, 0x08, 0xE8], Stored = [0x89, 0x38];
    private static readonly byte[] CopyFreed = [0x48, 0x8B, 0x4C, 0x24, 0x38, 0x49, 0x8B, 0xD6, 0x48, 0x8B, 0x01, 0xFF, 0x50, 0x10];

    /// <summary>
    /// The check's: mov [rsp+10h],rbx; mov [rsp+18h],rdi; push rbp; lea rbp,[rsp-30h]; sub rsp,130h; mov rbx,rcx; xor
    /// edi,edi; mov rcx,[rcx+8]; cmp [rcx+4A4h],edi; jne, call (the holder), lea rcx,[rax+70h]; lea r8,[rax+8]; lea
    /// rdx,[rsp+50h]; call (<paramref name="subtract"/>), nop; lea rcx,[rsp+50h]; call (the emptiness test); test al,al; jne.
    /// </summary>
    private static (nint Holder, nint IsEmpty) ReadCheck((nint At, nint Begin, nint End) f, nint subtract)
    {
        var (at, end) = (f.At, f.End);
        var after = After(at, end, CheckHead);
        var (holder, afterHolder) = Call(after, end, CallOnly);
        Expect(afterHolder, Sides, "the mission's check does not subtract the holder's two compositions as expected");
        var (target, afterTarget) = Call(afterHolder + Sides.Length, end, CallOnly);
        if (target != subtract) throw new InvalidOperationException("the mission's check does not call the composition's subtraction that is hooked");
        var (isEmpty, afterEmpty) = Call(afterTarget, end, Emptied);
        Expect(afterEmpty, EmptyTest, "the mission's check does not test the subtraction's emptiness where expected");
        return (holder, isEmpty);
    }

    private static readonly byte[] CheckHead = [0x48, 0x89, 0x5C, 0x24, 0x10, 0x48, 0x89, 0x7C, 0x24, 0x18, 0x55, 0x48, 0x8D, 0x6C, 0x24, 0xD0, 0x48, 0x81, 0xEC, 0x30, 0x01, 0x00, 0x00, 0x48, 0x8B, 0xD9, 0x33, 0xFF, 0x48, 0x8B, 0x49, 0x08, 0x39, 0xB9, 0xA4, 0x04, 0x00, 0x00, 0x0F, 0x85];
    private static readonly byte[] CallOnly = [0xE8];
    private static readonly byte[] Sides = [0x48, 0x8D, 0x48, 0x70, 0x4C, 0x8D, 0x40, 0x08, 0x48, 0x8D, 0x54, 0x24, 0x50];
    private static readonly byte[] Emptied = [0x90, 0x48, 0x8D, 0x4C, 0x24, 0x50, 0xE8], EmptyTest = [0x84, 0xC0, 0x0F, 0x85];

    /// <summary>
    /// The search's: its head down to the out array's initialisation (the first call), the source's holder (the second
    /// call, mov rcx,rdi before) and its composition at +0x70 kept, the fleets' pointers and count read, then per fleet
    /// (mov rbx,[r13]; mov rcx,rbx; call: disabled, test al,al; jne) and per task force: the fleet's task forces (call),
    /// their pointers and count, the source compared and jumped over, the assert's flag compared with 0, the kind at
    /// +0x374 compared with 8 and the flag again, the reinforcing on its own (call; test al,al; je), the orders (call;
    /// cmp [rax+0Ch],0; jne), the holder again (call), the overlap (mov r8,rsi; lea rdx,[rbp-61h]; mov rcx,rax; call),
    /// the emptiness test (call; movzx edi,al), and the array's growth when a pointer is put in: the capacity made a
    /// float, times the factor (xmm6), cut to an int.
    /// </summary>
    private static Found ReadFind((nint At, nint Begin, nint End) f)
    {
        var (at, end) = (f.At, f.End);
        var growth = Global(After(at, end, Factor));
        var (arrayInit, afterInit) = Call(at, end, FindHead);
        var (holder, afterHolder) = Call(afterInit, end, HolderCall);
        _ = After(afterHolder, end, Available);
        var (disabled, afterDisabled) = Call(afterHolder, end, FleetCall);
        Expect(afterDisabled, DisabledTest, "the reinforcement search does not test a fleet's being disabled where expected");
        var (taskForces, afterTaskForces) = Call(afterDisabled, end, FleetCall);
        var afterList = After(afterTaskForces, end, List);
        var afterSource = After(afterList, end, Source);
        var assertAt = After(afterSource, end, AssertRead);
        var assert = Flag(assertAt);
        AssertJump(assertAt);
        var afterKind = After(assertAt, end, KindRead);
        var again = After(afterKind, end, AssertRead);
        if (Flag(again) != assert) throw new InvalidOperationException("the reinforcement search does not read the assert's flag it began with");
        AssertJump(again);
        var (auto, afterAuto) = Call(again, end, FleetCall);
        Expect(afterAuto, AutoTest, "the reinforcement search does not test a task force's reinforcing on its own where expected");
        var (orders, afterOrders) = Call(afterAuto, end, FleetCall);
        Expect(afterOrders, OrdersTest, "the reinforcement search does not test the orders' count where expected");
        var (holderAgain, afterHolderAgain) = Call(afterOrders, end, FleetCall);
        if (holderAgain != holder) throw new InvalidOperationException("the reinforcement search does not ask a candidate's holder as the source's");
        var (overlap, afterOverlap) = Call(afterHolderAgain, end, OverlapCall);
        var (isEmpty, afterEmpty) = Call(afterOverlap, end, Emptied2);
        Expect(afterEmpty, Taken, "the reinforcement search does not take the emptiness test's answer where expected");
        _ = After(afterEmpty, end, Grow);
        return new Found(arrayInit, holder, disabled, taskForces, assert, auto, orders, overlap, isEmpty, *(float*)growth);
    }

    // The head: mov rax,rsp; mov [rax+18h],r8; mov [rax+8],rcx; push rbp; push rbx; push rsi; push rdi; push r12;
    // push r13; push r14; push r15; lea rbp,[rax-5Fh]; sub rsp,0C8h; movaps [rax-58h],xmm6; mov rdi,r8; mov rbx,rdx;
    // mov r14,rcx; mov [rbp-79h],0; call (the out array's initialisation). movss xmm6,[rip+disp32] the growth's factor.
    private static readonly byte[] FindHead = [0x48, 0x8B, 0xC4, 0x4C, 0x89, 0x40, 0x18, 0x48, 0x89, 0x48, 0x08, 0x55, 0x53, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x8D, 0x68, 0xA1, 0x48, 0x81, 0xEC, 0xC8, 0x00, 0x00, 0x00, 0x0F, 0x29, 0x70, 0xA8, 0x49, 0x8B, 0xF8, 0x48, 0x8B, 0xDA, 0x4C, 0x8B, 0xF1, 0xC7, 0x45, 0x87, 0x00, 0x00, 0x00, 0x00, 0xE8];
    private static readonly byte[] Factor = [0xF3, 0x0F, 0x10, 0x35];
    private static readonly byte[] HolderCall = [0xC7, 0x45, 0x87, 0x01, 0x00, 0x00, 0x00, 0x48, 0x8B, 0xCF, 0xE8];
    private static readonly byte[] Available = [0x48, 0x8D, 0x70, 0x70, 0x48, 0x89, 0x75, 0x8F, 0x4C, 0x8B, 0x2B, 0x4C, 0x89, 0x6D, 0x7F, 0x48, 0x63, 0x43, 0x0C];
    private static readonly byte[] FleetCall = [0x48, 0x8B, 0xCB, 0xE8];
    private static readonly byte[] DisabledTest = [0x84, 0xC0, 0x0F, 0x85];
    private static readonly byte[] List = [0x4C, 0x8B, 0x38, 0x48, 0x63, 0x40, 0x0C], Source = [0x49, 0x8B, 0x1F, 0x48, 0x3B, 0xDF, 0x75];
    private static readonly byte[] AssertRead = [0x80, 0x3D], KindRead = [0x83, 0xBB, 0x74, 0x03, 0x00, 0x00, 0x08, 0x75];
    private static readonly byte[] AutoTest = [0x84, 0xC0, 0x0F, 0x84], OrdersTest = [0x83, 0x78, 0x0C, 0x00, 0x0F, 0x85];
    private static readonly byte[] OverlapCall = [0x4C, 0x8B, 0xC6, 0x48, 0x8D, 0x55, 0x9F, 0x48, 0x8B, 0xC8, 0xE8];
    private static readonly byte[] Emptied2 = [0x90, 0x48, 0x8B, 0xC8, 0xE8], Taken = [0x0F, 0xB6, 0xF8];
    private static readonly byte[] Grow = [0x66, 0x0F, 0x6E, 0xC1, 0x0F, 0x5B, 0xC0, 0xF3, 0x0F, 0x59, 0xC6, 0xF3, 0x0F, 0x2C, 0xF0];

    /// <summary>The compare of the assert's flag at <paramref name="at"/> (the displacement read) is followed by its je.</summary>
    private static void AssertJump(nint at)
    {
        if (*(byte*)(at + 4) != 0 || !new ReadOnlySpan<byte>((void*)(at + 5), 2).SequenceEqual(AssertJe)) throw new InvalidOperationException("the reinforcement search does not compare the assert's flag with 0 and jump as expected");
    }

    private static readonly byte[] AssertJe = [0x0F, 0x84];

    /// <summary>Where <paramref name="opcode"/> next is in [<paramref name="from"/>, <paramref name="to"/>): right after it.</summary>
    private static nint After(nint from, nint to, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + opcode.Length <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length;
        throw new InvalidOperationException($"the task forces' compositions do not contain {Convert.ToHexString(opcode)}");
    }

    /// <summary>The function called right after <paramref name="opcode"/> (which ends with the call) found after <paramref name="from"/>, and where that call ends.</summary>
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

    /// <summary>The flag a cmp byte [rip+disp32],imm8 names: its displacement at <paramref name="at"/> is followed by the byte compared with.</summary>
    private static nint Flag(nint at) => at + 5 + *(int*)at;
}
