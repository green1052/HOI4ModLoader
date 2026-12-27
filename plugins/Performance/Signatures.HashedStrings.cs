using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the hashed strings' index (HashedStrings): the lookups of a hashed string in a table ----

    /// <summary>
    /// A lookup of a hashed string in a table (values, key, keys) -> the value after the first key with the key's hash
    /// and its text, capital letters aside, or the first value: the keys array's count (at +0xC) against the values
    /// array's, then a walk of the keys. Matched 23 times, once per table type: all begin the same, the displacement
    /// of the flag they check is each one's own.
    /// </summary>
    [Signature(23)] public const string HashedStringFind =
        "48 89 5C 24 10 57 41 56 41 57 48 83 EC 30 80 3D ?? ?? ?? ?? 00 4D 8B F0 48 8B FA 4C 8B F9 74 59";
}
