using System.Runtime.InteropServices;
using HOI4ModLoader;

namespace Performance;

/// <summary>
/// A task force's modifier value: after the owner's modifier is read, a second one is looked up, multiplied with the
/// first and added to it. When the first is 0 nothing can be added: the lookup and the sum are jumped over. The place
/// is written only while the game's bytes there are the expected ones.
/// </summary>
internal sealed unsafe class TaskForceWeather
{
    private static readonly byte[] Add = [0x48, 0x01, 0x16]; // add [rsi],rdx: the sum the block ends with

    internal void Install(Logger log) => Part.Try(log, "the task forces' zero modifier", Install);

    private static void Install()
    {
        var site = Sig.Find(Signatures.TaskForceModifier);
        var skip = Read(site, Sig.Function(site).End);
        _ = Patches.Asm(site, 8, "use64", "cmp qword [rax], 0", "jne no_skip",
            $"mov rax, 0x{skip:X}", "jmp rax",
            "no_skip:", "mov rbx, rax", "lea rdx, [rsp+78h]");
    }

    /// <summary>
    /// Where the block ends that looks the second modifier up after the first was read at <paramref name="site"/> (mov
    /// rbx,rax; lea rdx,[rsp+78h]; mov rcx,rbp; call): right after the sum, one of the next 0x48 bytes.
    /// </summary>
    internal static nint Read(nint site, nint end)
    {
        if (*(byte*)(site - 5) != 0xE8) throw new InvalidOperationException("the task force's modifier is not read right after a call");
        ReadOnlySpan<byte> code = new((void*)(site + 16), (int)Math.Min(0x48L, end - site - 16));
        for (var i = 0; i + Add.Length <= code.Length; i++)
            if (code.Slice(i, Add.Length).SequenceEqual(Add)) return site + 16 + i + Add.Length;
        throw new InvalidOperationException("the task force's second modifier is not summed where expected");
    }
}
