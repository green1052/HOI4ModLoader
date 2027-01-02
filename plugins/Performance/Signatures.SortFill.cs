using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the sort of 16-byte items (SortItem16), the fill of 16-bit words (FillU16), the ring buffer's sum (RingBufAccum64), the supply leaf's scaling (GaussMulLeaf) ----

    /// <summary>
    /// The stable sort's insertion pass over 16-byte items (first, last) -> last: push rsi, push rdi, sub rsp,48h,
    /// mov rsi,rdx, mov rdi,rcx, the empty range returning at once. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string SortItem16 =
        "40 56 57 48 83 EC 48 48 8B F2 48 8B F9 48 3B CA";

    /// <summary>
    /// Fill(first, last, value*) -> void: sub rsp,28h, the first pointer kept in r9, the byte length (mov rax,rdx;
    /// sub rax,r9), the value's word compared with 0 (cmp [r8],ecx) for the memset way. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string FillU16 =
        "48 83 EC 28 4C 8B C9 48 8B C2 49 2B C1 33 C9 4C 8B D2";

    /// <summary>
    /// The ring buffer's sum (array, ring, include current) -> void: movzx r10d,byte ptr [rdx+28h] (the full byte)
    /// and movzx r13d,r8b (the flag) read before anything else. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string RingBufAccum64 =
        "48 89 5C 24 08 48 89 6C 24 18 48 89 74 24 20 57 41 54 41 55 41 56 41 57 44 0F B6 52 28";

    /// <summary>
    /// The supply leaf's scaling (self, out, unused, item) -> out: mov rsi,rdx, mov rbx,rcx, then the series of
    /// -100000 asked for (mov rdx,0FFFFFFFFFFFE7960h). The match is the function's first bytes.
    /// </summary>
    [Signature] public const string GaussMulLeaf =
        "48 89 5C 24 10 48 89 74 24 18 57 48 83 EC 20 48 8B F2 48 8B D9 48 C7 C2 60 79 FE FF";
}
