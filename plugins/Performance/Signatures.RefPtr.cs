using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the two reference-pointer getters (RefPtrFast) ----

    /// <summary>
    /// RefPtr&lt;T&gt;::Get (mutable) -> the pointer: push rbx, sub rsp,30h, the assert flag compared with 0 (the byte the
    /// patch reads), mov rbx,rcx, a jump to the return of [rcx] at +0x6F; else the flag once more, [rcx] against null,
    /// and the assert with the line 0x7C. Told from its many twins by the flag and the line.
    /// </summary>
    [Signature] public const string RefPtrMut =
        "40 53 48 83 EC 30 80 3D 74 B2 13 02 00 48 8B D9 74 5D 80 3D ?? ?? ?? ?? 00 75 54 48 83 39 00 75 4E 48 8D 05 ?? ?? ?? ?? C6 44 24 40 00 48 89 44 24 28 48 8D 15 ?? ?? ?? ?? 48 8D 44 24 40 41 B1 01 41 B8 7C 00 00 00 48 89 44 24 20 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 80 7C 24 40 00 88 05 ?? ?? ?? ?? 74 01 CC";

    /// <summary>
    /// RefPtr&lt;T&gt;::Get (constant) -> the pointer: the same shape as <see cref="RefPtrMut"/> with the same assert flag
    /// and the line 0x86.
    /// </summary>
    [Signature] public const string RefPtrConst =
        "40 53 48 83 EC 30 80 3D F4 B1 13 02 00 48 8B D9 74 5D 80 3D ?? ?? ?? ?? 00 75 54 48 83 39 00 75 4E 48 8D 05 ?? ?? ?? ?? C6 44 24 40 00 48 89 44 24 28 48 8D 15 ?? ?? ?? ?? 48 8D 44 24 40 41 B1 01 41 B8 86 00 00 00 48 89 44 24 20 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 80 7C 24 40 00 88 05 ?? ?? ?? ?? 74 01 CC";
}
