using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the fronts' debug text (FrontDebugSkip) ----

    /// <summary>
    /// A front's update, the loop that builds a text of the front's provinces for a log the game ships without: lea
    /// r14,[r15+8]; xor r13d,r13d; xorps xmm0,xmm0; movups [rbp-28h],xmm0; mov [rbp-18h],r13; mov qword
    /// [rbp-10h],0Fh; mov byte [rbp-28h],0; mov rdx,[r15]. The block begins 0x24 bytes earlier.
    /// </summary>
    [Signature] public const string FrontDebugLoop =
        "4D 8D 77 08 45 33 ED 0F 57 C0 0F 11 45 D8 4C 89 6D E8 48 C7 45 F0 0F 00 00 00 C6 45 D8 00 49 8B 17";
}
