using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the owner of an order among the orders' groups (OrderOwner) ----

    /// <summary>
    /// COrderGroupList::FindOwnerOf(list, order) -> the first group of the list (its groups at +0, their count at +0x0C)
    /// whose orders (at +0x210, their count at +0x21C) hold the order: the game compares every order of every group
    /// with it one by one.
    /// </summary>
    [Signature] public const string OrderFindOwner =
        "48 89 5C 24 08 4C 8B 01 4C 8B D2 48 63 41 0C 49 8D 1C C0 4C 3B C3 74 4B";
}
