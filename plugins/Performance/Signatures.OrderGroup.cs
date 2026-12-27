using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the orders' groups (OrderRoot): the root group and the parent group of an order ----

    /// <summary>
    /// COrder::GetRootGroup(order) -> the group at the top of the order's chain (its pointer at +0x20), marked out of
    /// date (the byte at +0x28) until asked: the write lock (calls at +0x28 and +0x3E) around the update (call at +0x30).
    /// </summary>
    [Signature] public const string OrderRootGroup =
        "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 56 41 57 48 83 EC 60 48 8B D9 4C 8D 71 10 80 79 28 00 74 1F";

    /// <summary>
    /// COrder::GetParentGroup(order) -> the group above the order (its pointer at +0x18), kept the same way: the same
    /// write lock and update (calls at +0x1A and +0x22).
    /// </summary>
    [Signature] public const string OrderParentGroup =
        "48 89 5C 24 08 57 48 83 EC 20 48 8B F9 48 8D 59 10 80 79 28 00 74 1F 48 8B CB";
}
