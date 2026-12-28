using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the units' supply weight (SupplyUnitWeight): one worker body ----

    /// <summary>
    /// The supply update's worker share over the provinces: its body loads the magic number of a division by
    /// 100000 (mov r14,29F16B11C6D1E109h) and one as the least threshold, then reads the map through the context
    /// and each province's need (mov rax,[r12+A0h]) and units. The head hooked is the function that ends where
    /// this piece begins.
    /// </summary>
    [Signature] public const string SupplyUnitWeight =
        "49 BE 09 E1 D1 C6 11 6B F1 29 4D 89 7B C0 41 BB 01 00 00 00";
}
