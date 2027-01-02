using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the target entry's country tag match (CountryTagMatch) ----

    /// <summary>
    /// The match (self, query{tag, index}) -> the entry or null: movsxd r13,[rcx+4B4h] (the count), the entries of
    /// 0x220 bytes (add rbx,r14; imul rax,220h) each resolved through its tag at +0x198 with the game's scope, compared
    /// with the query's two words. The match is the count's read and the loop's first bytes.
    /// </summary>
    [Signature] public const string CountryTagMatch =
        "4C 63 A9 B4 04 00 00 4D 85 ED 0F 8E CD 00 00 00 8B FE 44 8B F6 0F 1F 80 00 00 00 00 48 8B 98 A8 04 00 00 49 03 DE";
}
