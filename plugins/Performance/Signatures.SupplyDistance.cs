using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply distance's division (SupplyDistance): one loop over a province's (node, country) pairs ----

    /// <summary>
    /// The supply's loop over a province's (node, country) pairs: the node's distance (mov rcx,[r11+8]) times
    /// 100000 with the game's overflow check (mov rax,7FFFFFFFFFFFFFFE; add; cmp -4), divided by the pair's
    /// divisor with a division instruction (idiv r14), the sentinel mov ecx,-1 after it.
    /// </summary>
    [Signature] public const string SupplyDistanceDivision =
        "49 8B 4B 08 48 B8 FE FF FF FF FF FF FF 7F 48 03 C1 48 83 F8 FC 77 11 48 69 C1 A0 86 01 00 48 99 49 F7 FE 48 8B C8 EB 05 B9 FF FF FF FF";
}
