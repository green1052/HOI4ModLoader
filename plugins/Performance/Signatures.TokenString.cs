using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the lexer's token strings (TokenString): the read and the table's grower ----

    /// <summary>
    /// GetTokenString(index) -> the string of a lexer token: the game's own while the table is not set up (the byte
    /// the cmp at +9 refers to); the empty string (lea at +0x76) past the last (the cmp at +0x17); else from the table
    /// (the add at +0x93) under the lock (the lea at +0x83).
    /// </summary>
    [Signature] public const string TokenString =
        "40 53 48 83 EC 30 48 63 D9 80 3D ?? ?? ?? ?? 00 75 05 E8 ?? ?? ?? ?? 3B 1D ?? ?? ?? ?? 7E 64 80 3D ?? ?? ?? ?? 00 74 4E 80 3D ?? ?? ?? ?? 00 75 45";

    /// <summary>
    /// The lexer's token table being grown (context): the body pattern the reference anchors on lies in it, and the
    /// table's pointer is read throughout.
    /// </summary>
    [Signature] public const string TokenTableGrow =
        "48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 57 48 83 EC 30 80 3D ?? ?? ?? ?? 00 74 59 80 3D ?? ?? ?? ?? 00 75 50 8B 05 ?? ?? ?? ?? 90 85 C0 7F 45 48 8D 05";
}
