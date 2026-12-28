using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the pointer array's remove (PtrArrayRemove), the 2D object's deletion (TwoDObjectDelete) ----

    /// <summary>
    /// RemovePointer(array, pointer) -> how many went out: the first place holding the pointer (the data at +0, the
    /// size at +0xC) walked for, then the rest moved down over every other occurrence.
    /// </summary>
    [Signature] public const string PtrArrayRemove =
        "48 89 5C 24 08 4C 8B C9 45 33 C0 8B 49 0C 48 8B DA 85 C9 7E 1C 4C 8B 12 49 8B 01 0F 1F 44 00 00 4C 39 10 74 0C 41 FF C0 48 83 C0 08 44 3B C1 7C EF";

    /// <summary>
    /// C2DObjectManager::Delete(manager, object, deferred) -> void: the object's deferred byte (+0x145) compared with 0,
    /// then the debug break with the message of a second deletion, else slot 12 of the object called. The match is the
    /// function's first bytes, in the function that names the message.
    /// </summary>
    [Signature(Anchor = "trying to delete the same 2d object twice")] public const string TwoDObjectDelete =
        "48 89 74 24 18 48 89 54 24 10 57 48 83 EC 30 80 BA 45 01 00 00 00 41 0F B6 F0 48 8B F9 74 6E";
}
