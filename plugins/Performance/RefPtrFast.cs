using HOI4ModLoader;

namespace Performance;

/// <summary>
/// Two of the game's reference-pointer getters (the ones the army's organisation regain and the front line ask all the
/// time) make a frame, then compare the debug-assert flag with 0, and only then return the pointer. Here the flag is
/// compared first: when it is 0 the pointer is returned at once; otherwise the frame is made as the game makes it
/// and its own assert path runs on. In assembly, at each getter's first 18 bytes.
/// </summary>
internal static unsafe class RefPtrFast
{
    private const int Length = 18, FlagCompare = 6, Fast = 0x6F;

    /// <summary>Installs the fast return at both getters; the flag is read from each getter's own comparison.</summary>
    internal static void Install(Logger log)
    {
        foreach (var (pattern, what) in new[] { (Signatures.RefPtrMut, "the mutable reference-pointer getter"), (Signatures.RefPtrConst, "the constant reference-pointer getter") })
            Part.Try(log, what, () =>
            {
                var at = Sig.Find(pattern);
                Patches.Asm(at, Length, Code(Flag(at)));
            });
    }

    /// <summary>The flag the getter at <paramref name="at"/> compares with 0 (cmp byte ptr [rip+disp],0 at +6).</summary>
    internal static nint Flag(nint at)
    {
        var code = (byte*)at + FlagCompare;
        if (code[0] != 0x80 || code[1] != 0x3D || code[6] != 0x00) throw new InvalidOperationException("the assert flag is not compared where it was expected");
        return (nint)(code + 7 + *(int*)(code + 2));
    }

    /// <summary>Whether the getter at <paramref name="at"/> has the shape the patch is made for: the frame, the flag, the early return at +0x6F.</summary>
    internal static bool Shaped(byte* at, int[] shape)
    {
        for (var i = 0; i < shape.Length; i++)
            if (shape[i] >= 0 && at[i] != (byte)shape[i]) return false;
        return at[Fast] == 0x48 && at[Fast + 1] == 0x8B && at[Fast + 2] == 0x01;
    }

    /// <summary>
    /// The 18 bytes the getter begins with are replaced by: the flag compared with 0; when it is not 0 the game's frame
    /// (push rbx, sub rsp,30h, mov rbx,rcx) and on to the assert path; else the pointer read and returned.
    /// </summary>
    internal static string[] Code(nint flag) =>
    [
        "use64",
        $"mov rax, 0x{(ulong)flag:X}",
        "cmp byte [rax], 0",
        "jne @f",
        "mov rax, [rcx]",
        "ret",
        "@@:",
        "push rbx",
        "sub rsp, 30h",
        "mov rbx, rcx",
    ];

    /// <summary>The getter's first bytes as the game has them, the jump distances apart: the shape the patch needs.</summary>
    internal static readonly int[] Shape = [0x40, 0x53, 0x48, 0x83, 0xEC, 0x30, 0x80, 0x3D, -1, -1, -1, -1, 0x00, 0x48, 0x8B, 0xD9, 0x74, 0x5D];
}
