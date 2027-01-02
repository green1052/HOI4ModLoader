using System.Runtime.InteropServices;
using HOI4ModLoader;

namespace Performance;

/// <summary>
/// A country's hourly loop over its armies (in CCountry's hourly update, at 0x76145E): the game's own loop with the
/// list and its count read again at every army, so that an army destroyed, or a list moved, shortened or gone while
/// the loop runs (the game holds the list's start and its end from before, and follows a null army), ends the loop or
/// passes the army over instead of reading what is no longer there. An army's hourly update is its virtual function
/// 0x90, and an army in combat counts at the country's 0x1328, as before. The game's seven bytes that read the list
/// are written over with a call of a helper without a managed frame that jumps back to where the game's loop ends;
/// the code around the call is checked first.
/// </summary>
internal sealed unsafe class ArmyLoopShield
{
    // The country: its armies (the pointers at 0x290, their count at 0x29C) and its count of armies in combat (at
    // 0x1328). An army's hourly update: its virtual slot 18. The list's read, the seven bytes written over.
    private const int Armies = 0x290, Count = 0x29C, InCombat = 0x1328, Slot = 0x90, Replaced = 7;

    // The loop's head: mov rsi,[rbx+290h]; movsxd rax,[rbx+29Ch]; lea r14,[rsi+rax*8]; cmp rsi,r14; je (a byte after).
    private static readonly byte[] Head = [0x48, 0x8B, 0xB3, 0x90, 0x02, 0x00, 0x00, 0x48, 0x63, 0x83, 0x9C, 0x02, 0x00, 0x00, 0x4C, 0x8D, 0x34, 0xC6, 0x49, 0x3B, 0xF6, 0x74];
    // Before it: mov [rbx+1328h],r15d, the count of armies in combat set to 0.
    private static readonly byte[] Reset = [0x44, 0x89, 0xBB, 0x28, 0x13, 0x00, 0x00];
    // The loop's body: mov rdi,[rsi]; mov rax,[rdi]; mov rcx,rdi; call [rax+90h]; mov rcx,rdi; call (whether in combat).
    private static readonly byte[] Body = [0x48, 0x8B, 0x3E, 0x48, 0x8B, 0x07, 0x48, 0x8B, 0xCF, 0xFF, 0x90, 0x90, 0x00, 0x00, 0x00, 0x48, 0x8B, 0xCF, 0xE8];
    // After it: test al,al; je; inc [rbx+1328h]; add rsi,8; cmp rsi,r14; jne back to the body.
    private static readonly byte[] Tail = [0x84, 0xC0, 0x74, 0x06, 0xFF, 0x83, 0x28, 0x13, 0x00, 0x00, 0x48, 0x83, 0xC6, 0x08, 0x49, 0x3B, 0xF6, 0x75];

    private static Logger _log = null!;
    private static nint _label;
    private static delegate* unmanaged<nint, byte> _inCombat;

    internal void Install(Logger log) => Part.Try(log, "the countries' armies' hourly loop", () =>
    {
        _log = log;
        var site = Sig.Find(Signatures.CountryArmyLoop);
        var (resume, inCombat) = Read(site, Sig.Function(site));
        _inCombat = (delegate* unmanaged<nint, byte>)inCombat;
        _label = Breadcrumb.Label($"Performance army loop ({Breadcrumb.Where(site)})");
        // The country is in rbx. The helper keeps every register the code after the loop reads (r15d was cleared before).
        _ = Patches.Asm(site, Replaced, "use64", "mov rcx, rbx", $"mov rax, 0x{(nint)(delegate* unmanaged<nint, void>)&Hourly:X}", "call rax", $"mov rax, 0x{resume:X}", "jmp rax");
    });

    /// <summary>The loop as the game calls it from the written bytes: the crash log may name it, and nothing may throw out of here.</summary>
    [UnmanagedCallersOnly]
    private static void Hourly(nint country)
    {
        var crumb = Breadcrumb.Enter(_label);
        try { Walk(country, _inCombat); }
        catch (Exception e) { _log.Once("the countries' armies' hourly loop", e); }
        finally { Breadcrumb.Leave(crumb); }
    }

    /// <summary>
    /// The game's loop over the country's armies, with the list read again at every army: nothing for no country or
    /// none counted. The count is taken once; at every army the count and the list are read again, the loop ending
    /// when the army lies past the count or the list is gone, a null army passed over. An army's hourly update is its
    /// virtual function at 0x90; one in combat counts at the country's 0x1328.
    /// </summary>
    internal static void Walk(nint country, delegate* unmanaged<nint, byte> inCombat)
    {
        if (country == 0) return;
        var count = *(int*)(country + Count);
        if (count <= 0) return;
        for (var i = 0; i < count; i++)
        {
            if (i >= *(int*)(country + Count)) break;
            var armies = *(nint*)(country + Armies);
            if (armies == 0) break;
            var army = *(nint*)(armies + i * 8L);
            if (army == 0) continue;
            ((delegate* unmanaged<nint, void>)(*(nint*)(*(nint*)army + Slot)))(army);
            if (inCombat(army) != 0) ++*(int*)(country + InCombat);
        }
    }

    /// <summary>
    /// Where the loop ends (the short jump after its start is compared with its end) and the game's function asked
    /// whether an army is in combat, from the loop's head at <paramref name="site"/>: the count of armies in combat
    /// set to 0 right before, the head's reads and the jump, then the body (an army taken, its virtual function 0x90
    /// called, the combat asked) and the tail that counts, steps and jumps back to the body, ending where the head jumps.
    /// </summary>
    internal static (nint Resume, nint InCombat) Read(nint site, (nint Begin, nint End) function)
    {
        Expect(site, Head, "a country's army loop does not begin with its list, count and end as expected");
        Expect(site - Reset.Length, Reset, "a country's army loop does not follow its count of armies in combat being set to 0");
        var resume = site + Head.Length + 1 + *(sbyte*)(site + Head.Length);
        var body = After(site + Head.Length + 1, resume, Body);
        Expect(body + 4, Tail, "a country's army loop does not count its armies in combat and step as expected");
        // The tail ends at the loop's end (its last jump's byte of distance before it), and that jump goes back to the body.
        if (body + 4 + Tail.Length + 1 != resume || resume + *(sbyte*)(resume - 1) != body - Body.Length || resume > function.End)
            throw new InvalidOperationException("a country's army loop does not end where its jump goes");
        return (resume, body + 4 + *(int*)body);
    }

    /// <summary>Where <paramref name="opcode"/> next is in [<paramref name="from"/>, <paramref name="to"/>): right after it.</summary>
    private static nint After(nint from, nint to, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + opcode.Length <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length;
        throw new InvalidOperationException($"a country's army loop does not contain {Convert.ToHexString(opcode)}");
    }

    private static void Expect(nint at, byte[] opcode, string what)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode)) throw new InvalidOperationException(what);
    }
}
