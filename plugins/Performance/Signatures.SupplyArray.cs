using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply lists (SupplyArray): the list of 4-byte entries made longer ----

    /// <summary>
    /// CPdxArray&lt;int32&gt;::Resize(list, new size, fill value) -> void: a list that is only made shorter ends at
    /// the size's write; one made longer within its room (+8) fills the added entries from the value (a zero value
    /// is a memset), and one beyond it grows first. The match is in the filling part, after the branch.
    /// </summary>
    [Signature] public const string SupplyArrayResize =
        "41 83 3E 00 48 8B C8 49 8B 07 4C 8D 0C 88 75 2C 4C 63 C2 49 8B C9 49 C1 E0 02 33 D2 E8";
}
