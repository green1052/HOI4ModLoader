using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the fast fills (FastFill): three in the supply's naval base check ----

    /// <summary>movsx rax, r15w (always -1); rep stosw: 0xFFFF words.</summary>
    [Signature] public const string FillWordR15 = "49 0F BF C7 66 F3 AB";

    /// <summary>movsx rax, r14w (always -1); rep stosw: 0xFFFF words.</summary>
    [Signature] public const string FillWordR14 = "49 0F BF C6 66 F3 AB";

    /// <summary>movsx rax, r14w (always -1); mov rdi, r13; rep stosw: 0xFFFF words to the array at r13.</summary>
    [Signature] public const string FillWordR14KeepRdi = "49 0F BF C6 49 8B FD 66 F3 AB";
}
