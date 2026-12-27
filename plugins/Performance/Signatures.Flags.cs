using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the flags' index (FlagIndex): a flag container's lookup, addition and removal ----

    /// <summary>
    /// CFlagContainer::Find(container, flag) -> the flag's entry (48 bytes, its id at +8) or nothing: walks the
    /// entries from the first.
    /// </summary>
    [Signature] public const string FlagFind =
        "48 63 41 14 45 33 C9 85 C0 7E 28 4C 8B 59 08 4C 8B D0 45 8B C1 49 8D 43 08 0F 1F 80 ?? ?? ?? ?? 39 10 74 12 41 FF C1 49 FF C0 48 83 C0 30 4D 3B C2 7C ED 33 C0 C3 49 63 C1 48 8D 04 40 48 C1 E0 04 49 03 C3 C3";

    /// <summary>CFlagContainer::Add(container, flag) -> the flag's entry: looks for the flag first, then adds it.</summary>
    [Signature] public const string FlagAdd =
        "48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 57 41 56 41 57 48 83 EC 50 48 63 41 14 45 33 FF 8B DA 48 8B E9 45 8B C7 85 C0 7E 2C 48 8B 71 08 4C 8B C8 41 8B D7 48 8D 46 08";

    /// <summary>The array's removal (array, index): moves the last flag entry over the one at the index.</summary>
    [Signature] public const string FlagRem =
        "40 56 48 83 EC 20 4C 8B 09 48 8B F1 48 63 41 0C 4C 8D 04 40 48 63 C2 4D 03 C0 48 8D 14 40 43 8B 44 C1 D8";
}
