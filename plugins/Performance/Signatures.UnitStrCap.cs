using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a unit's strength cap (UnitStrCap) ----

    /// <summary>
    /// A unit's strength cap: push rbx; sub rsp,20h; mov rbx,rcx; add rcx,740h; cmp dword [rcx],0; jne; cmp dword
    /// [rcx+4],0; je: the unit's strength handle, resolved by the call that follows and multiplied into the cap.
    /// </summary>
    [Signature] public const string UnitStrCap =
        "40 53 48 83 EC 20 48 8B D9 48 81 C1 40 07 00 00 83 39 00 75 06 83 79 04 00 74 73";
}
