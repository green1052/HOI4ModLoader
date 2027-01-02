using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply routes' least values (SupRouteMinVals) ----

    /// <summary>
    /// A country's supply routes' least values: mov [rsp+20h],rbp; push rdi; sub rsp,20h; mov rax,[rcx+80h]; mov
    /// rdi,[rax+218h]; movsxd rax,[rax+224h]: the routes' entries and their count.
    /// </summary>
    [Signature] public const string SupRouteMinVals =
        "48 89 6C 24 20 57 48 83 EC 20 48 8B 81 80 00 00 00 48 8B B8 18 02 00 00";
}
