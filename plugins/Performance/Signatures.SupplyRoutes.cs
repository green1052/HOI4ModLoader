using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the non-local routes' scope (SupplyMemo.Routes): where the thread's memo is opened ----

    /// <summary>
    /// A country's non-local routes(country supply, supply system, country context, all countries' supplies): the
    /// function that names the check "!_NonLocalNodes.Contains( NodeProvince )", which its first use of the context
    /// precedes (the int at 0x1A8 against -1). The match is the function's first bytes.
    /// </summary>
    [Signature] public const string SupplyNonLocalRoutes =
        "4C 89 4C 24 20 4C 89 44 24 18 48 89 54 24 10 48 89 4C 24 08 55 53 56 57 41 54 41 55 41 56 41 57 48 8D 6C 24 E1 48 81 EC B8 00 00 00 49 8B D9 49 8B F8 48 8B F2 4C 8B F9 83 B9 A8 01 00 00 FF";
}
