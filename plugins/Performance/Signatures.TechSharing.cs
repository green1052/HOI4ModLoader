using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a technology sharing group's researched members (TechSharing) ----

    /// <summary>
    /// CTechnologySharing::CountResearched(sharing, technology) -> how many members researched it: for every member
    /// (a tag, four bytes each, the array at +0x18 and its count at +0x24) its country is looked up, the technology's
    /// entry found in the country's list and the entry's status asked; a status of 4 counts.
    /// </summary>
    [Signature] public const string TechSharingCount =
        "48 89 5C 24 10 48 89 6C 24 18 48 89 7C 24 20 41 56 48 83 EC 20 48 8B 79 18 33 DB 48 63 41 24 4C 8B F2 48 8D 2C 87 48 3B FD 74 59";
}
