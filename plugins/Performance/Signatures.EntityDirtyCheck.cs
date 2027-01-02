using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the entities' dirty check (EntityDirtyCheck) ----

    /// <summary>
    /// A unit's entities' dirty check: mov r11,rsp; push r15; sub rsp,50h; cmp qword [rcx+2F8h],0; mov r15,rcx: a
    /// unit with nothing at +0x2F8 goes on to its adjacent provinces' units.
    /// </summary>
    [Signature] public const string EntityDirtyCheck =
        "4C 8B DC 41 57 48 83 EC 50 48 83 B9 F8 02 00 00 00 4C 8B F9";
}
