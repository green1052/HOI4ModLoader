using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the variable map's clear (VarMap), by its first instructions ----

    /// <summary>
    /// CVariableMap::Clear(variable map): while the count (at +0x20) is above zero, each bucket whose probe length is
    /// set has its name destroyed by a call, its probe length zeroed and the count lowered. The buckets' buffer stays.
    /// </summary>
    [Signature] public const string VarMapClear =
        "48 89 5C 24 08 57 48 83 EC 20 8B 41 20 48 8B F9 48 8B 59 18 85 C0 7E 20 80 7B 04 00 74 12 48 8B CB E8 ?? ?? ?? ?? C6 43 04 00 FF 4F 20";
}
