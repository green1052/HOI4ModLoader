using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the state trade sync (StateTradeSync): a country's trade list against its states ----

    /// <summary>
    /// A country's trade list brought in line with its states (self): the owner's tag at +0x20 is indexed and its
    /// country's diplomacy taken, then the entries at +0x7B8 whose controller no longer matches go. The match is the
    /// function's first byte.
    /// </summary>
    [Signature] public const string StateTradeSync =
        "48 89 5C 24 20 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 40 0F 29 74 24 30";
}
