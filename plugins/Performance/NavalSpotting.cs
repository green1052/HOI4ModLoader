using System.Runtime.InteropServices;
using HOI4ModLoader;

namespace Performance;

/// <summary>
/// A naval mission's hourly update works its spotting out whether or not the mission has any: while the mission's
/// kind spots nothing (the byte at 0x30 off, and its type at 0x14 neither 1 nor 3 in a combat), the block that works
/// the spotting out is jumped over and the registers it leaves are set as it leaves them. With a log, a desync
/// recording or an assert on, the game's own code runs. Two places are written, each only while the game's bytes
/// there are the expected ones.
/// </summary>
internal sealed unsafe class NavalSpotting
{
    /// <summary>The three flags of the game's out-of-sync log whose being on makes the game's own code run.</summary>
    internal readonly record struct Places(nint Mid, nint End, nint Log, nint Desync, nint Assert);

    // Where the spotting begins: mov rbx,[rsi+8]; xor r8d,r8d; lea rdx,[rbp-79h]; mov rcx,rsi; call; ... then the
    // task force's modifier 0x2A asked for (mov r8d,2Ah; mov rdx,rbx; lea rcx,[rbp+67h]; call).
    private static readonly byte[] Begin = [0x48, 0x8B, 0x5E, 0x08, 0x45, 0x33, 0xC0];
    private static readonly byte[] Log500 = [0x41, 0xB8, 0x00, 0x05, 0x00, 0x00, 0x48, 0x8D, 0x15]; // mov r8d,500; lea rdx,[..]: the out-of-sync log's text
    private static readonly byte[] CallRdi = [0x48, 0x8B, 0xCF, 0xE8];                                // mov rcx,rdi; call: the spotting amount is logged
    private static readonly byte[] Store = [0x66, 0x0F, 0x7F, 0x75, 0x97];                            // movdqa [rbp-69h],xmm6: right after the log
    private static readonly byte[] Kind = [0x0F, 0xB6, 0x5E, 0x30, 0x84, 0xDB];                       // movzx ebx,byte [rsi+30h]; test bl,bl: where the block ends
    private static readonly byte[] Magic = [0x49, 0xBD, 0x09, 0xE1, 0xD1, 0xC6, 0x11, 0x6B, 0xF1, 0x29]; // mov r13,29F16B11C6D1E109h: set by the block

    internal void Install(Logger log) => Part.Try(log, "the naval missions' spotting", Install);

    private static void Install()
    {
        var start = Sig.Find(Signatures.NavalSpotting);
        var places = Read(Image.Game, start, Sig.Function(start));
        // Not logging, recording a desync or asserting, and nothing to spot: r13 the block's constant, rdi and rdx 0.
        _ = Patches.Asm(start, Begin.Length, "use64",
            $"mov rax, 0x{places.Log:X}", "cmp byte [rax], 0", "jne no_skip",
            $"mov rax, 0x{places.Desync:X}", "cmp byte [rax], 0", "jne no_skip",
            $"mov rax, 0x{places.Assert:X}", "cmp byte [rax], 0", "jne no_skip",
            "cmp byte [rsi+30h], 0", "je do_skip",
            "mov eax, [rsi+14h]", "cmp eax, 1", "je no_skip",
            "cmp eax, 3", "jne do_skip",
            "mov rax, [rsi+8]", "cmp dword [rax+1B4h], 0", "jle no_skip",
            "do_skip:",
            "mov r13, 0x29F16B11C6D1E109", "xor rdi, rdi", "xor edx, edx",
            $"mov rax, 0x{places.End:X}", "jmp rax",
            "no_skip:",
            "mov rbx, [rsi+8]", "xor r8d, r8d");
        // Halfway: a mission of type 1 goes on; anything else has nothing more to spot.
        _ = Patches.Asm(places.Mid, Store.Length, "use64",
            "cmp dword [rsi+14h], 1", "je no_skip",
            "xor edx, edx",
            $"mov rax, 0x{places.End:X}", "jmp rax",
            "no_skip:",
            "movdqa [rbp-69h], xmm6");
    }

    /// <summary>
    /// Where a naval mission's spotting block is, from where it begins at <paramref name="start"/> in the function
    /// [<paramref name="begin"/>, <paramref name="end"/>) of <paramref name="image"/>: the store after the out-of-sync
    /// log, the kind's read the block ends at, and the three flags the log reads (an assert's, then the first two a
    /// byte of which is compared with 0).
    /// </summary>
    internal static Places Read(Image image, nint start, (nint Begin, nint End) function)
    {
        var end = function.End;
        // Right after lea rdx,[rip+disp32], the text's address: its displacement is four bytes more.
        var logged = After(start, end, Log500) + 4;
        Expect(logged, CallRdi, "the spotting amount is not logged");
        // mov rcx,rdi; call rel32: the log, and right after it the store.
        var mid = logged + CallRdi.Length + 4;
        var log = Callee(mid);
        Expect(mid, Store, "the spotting block does not go on with a store");
        var blockEnd = After(mid, end, Kind) - Kind.Length + 4;
        _ = After(start, blockEnd, Magic);
        var (logBegin, logEnd) = image.Function(log);
        var assert = Global(After(logBegin, logEnd, [0x38, 0x05]), 4);
        nint first = 0, second = 0;
        for (var at = logBegin; at < logEnd && second == 0;)
        {
            at = After(at, logEnd, [0x80, 0x3D]);
            if (*(byte*)(at + 4) != 0) continue; // compared with something else than 0
            var flag = Global(at, 5);
            if (first == 0) first = flag;
            else if (flag != first) second = flag;
        }
        if (first == 0 || second == 0) throw new InvalidOperationException("the out-of-sync log does not read its two flags");
        return new Places(mid, blockEnd, first, second, assert);
    }

    /// <summary>Where <paramref name="opcode"/> next is in [<paramref name="from"/>, <paramref name="to"/>): right after it.</summary>
    private static nint After(nint from, nint to, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + opcode.Length <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length;
        throw new InvalidOperationException($"the naval mission's hourly update does not contain {Convert.ToHexString(opcode)}");
    }

    private static void Expect(nint at, byte[] opcode, string what)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode)) throw new InvalidOperationException(what);
    }

    /// <summary>The function called by the <c>call rel32</c> that ends at <paramref name="after"/>.</summary>
    private static nint Callee(nint after) => after + *(int*)(after - 4);

    /// <summary>The global a rip-relative instruction ending <paramref name="rest"/> bytes after its displacement at <paramref name="at"/> names.</summary>
    private static nint Global(nint at, int rest) => at + rest + *(int*)at;
}
