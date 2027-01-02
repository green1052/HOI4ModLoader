using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the static CRT's memcmp (CrtMemcmp) ----

    /// <summary>
    /// The exe's static CRT memcmp(a, b, n) -> -1, 0 or 1: sub rdx,rcx, cmp r8,8, the start compared by bytes until
    /// the first pointer is aligned to 8 (test cl,7), the end by quadwords byte-swapped. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string CrtMemcmp =
        "48 2B D1 49 83 F8 08 72 22 F6 C1 07 74 14 66 90 8A 01 3A 04 11 75 2C";
}
