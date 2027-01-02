using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the strength ratio (StrengthRatio) ----

    /// <summary>
    /// A country's strength ratio, a leaf without unwind information: mov r8,[rcx+150h]; mov r9,rdx; test r8,r8; jg;
    /// mov qword [rdx],0; mov rax,rdx; ret; mov rdx,[rcx+38h]; mov rax,7FFFFFFFFFFFFFFEh.
    /// </summary>
    [Signature] public const string StrengthRatio =
        "4C 8B 81 50 01 00 00 4C 8B CA 4D 85 C0 7F 0B 48 C7 02 00 00 00 00 48 8B C2 C3 48 8B 51 38 48 B8 FE FF FF FF FF FF FF 7F";
}
