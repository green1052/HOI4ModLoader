using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the burning's toggle (BurningToggle) ----

    /// <summary>
    /// A map object's burning toggle: mov [rsp+8],rbx; mov [rsp+10h],rsi; push rdi; sub rsp,20h; mov rsi,rcx; test
    /// dl,dl; je: the items at +0x1530 (their count at +0x153C) are switched on or cleared, and the byte at +0x1761 keeps the state.
    /// </summary>
    [Signature] public const string BurningToggle =
        "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B F1 84 D2 74 39 48 8B 99 30 15 00 00 48 63 81 3C 15 00 00";
}
