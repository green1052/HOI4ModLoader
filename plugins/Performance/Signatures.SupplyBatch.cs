using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the worker lambdas' shares (SupplyBatch): nine lambdas, each in two pieces, a head taking from the cursor and the body it falls into ----
    // The patterns lie in the bodies; the head hooked is the function that ends where the body begins.

    /// <summary>The supply update's node sort lambda: its body calls the nodes' stable sort (0xF45A70) for each share, then takes the next one.</summary>
    [Signature] public const string SupplySortLambda =
        "48 8D 4F 28 89 5C 24 44 E8 60 2D FF FF 3B DE 74 0A 8B C5 F0 0F C1 07";

    /// <summary>The countries' provinces lambda: its body reads a country's supply object through its pointer (0xF45870), works out its provinces (0x12B6280), and the object's second part (0x12C5F70).</summary>
    [Signature] public const string SupplyCountryProvincesLambda =
        "E8 CE 2A FF FF 48 8B C8 E8 D6 34 36 00 48 8B 06 48 8B 88 08 01 00 00 49 03 CE E8 B4 2A FF FF 48 8B C8 E8 AC 31 37 00";

    /// <summary>The countries' update lambda: its body reads a country's supply object through its pointer (0xF45870) and asks for its needs (0x12C4060) with the object and its part at 0x80.</summary>
    [Signature] public const string SupplyCountryUpdateLambda =
        "48 8B D0 48 8B 88 80 00 00 00 E8 0F 1D 37 00 FF C3 3B DF";

    /// <summary>
    /// The provinces' modifier lambda: its body takes the three pointers of its context (0x28, 0x30 with 0x10 more,
    /// 0x38 and 0x40), the modifier of 10000, and the provinces' ids.
    /// </summary>
    [Signature] public const string SupplyProvinceModifierLambda =
        "49 8B 47 28 BB A0 86 01 00 48 63 D7 48 8B 08 49 8B 47 40 48 63 14 91";

    /// <summary>The supply nodes' flags lambda: its body takes the node's id from the list, the system at 0x30 and the node's index at 0x108.</summary>
    [Signature] public const string SupplyFlagsLambda =
        "48 8B 45 28 48 63 D3 48 8B 08 48 8B 45 30 48 63 34 91 48 8B 88 08 01 00 00 48 8D 0C F1";

    /// <summary>
    /// The supply nodes' flow lambda: its body's one call (0x12B88E0) takes the node's data (0x320 bytes each, at
    /// 0x120), the system and the node's object (at 0x108).
    /// </summary>
    [Signature] public const string SupplyFlowLambda =
        "4C 8B 82 08 01 00 00 48 03 8A 20 01 00 00 4D 8B 04 C0 E8 E0 62 36 00 FF C3";

    /// <summary>The supply nodes' reset lambda: its body's one call (0x12B4850) takes each node's data, 0x320 bytes each, through the list at 0x28.</summary>
    [Signature] public const string SupplyResetLambda =
        "48 63 C3 48 69 C8 20 03 00 00 48 8B 46 28 48 03 08 E8 0A 1D 36 00";

    /// <summary>An army's members lambda: its body adds each member's adjustment (the int at 0x38) and calls the member function at 0x30.</summary>
    [Signature] public const string ArmyMemberLambda =
        "48 8B 47 28 48 63 4F 38 4C 63 C3 48 8B 10 4A 03 0C C2 FF 57 30 FF C3 3B DE";

    /// <summary>The strategic air wings' lambda: its body calls the range's body (0xCAAD40) with the context for each share, then takes the next one.</summary>
    [Signature] public const string StrategicAirLambda =
        "48 8D 4F 28 89 5C 24 44 E8 F0 28 FE FF 3B DE 74 0A 8B C5 F0 0F C1 07";
}
