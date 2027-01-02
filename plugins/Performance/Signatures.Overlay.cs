using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the overlay widgets' gather (OverlayGather) ----

    /// <summary>
    /// CGraphics::GatherOverlayGuiObjs(graphics, out buffer) -> how many were put there: of the 2D objects the
    /// graphics keeps (the list at +0x68, its count at +0x74), from the last to the first, each object's widget
    /// (the pointer at +0x148) with bit 3 of its byte at +0x75 set, bit 2 of it clear and bit 2 of its byte at
    /// +0x74 set goes into the buffer. A count of 0 or less puts nothing there.
    /// </summary>
    [Signature] public const string OverlayGather = "8B 41 74 45 33 D2 83 E8 01 4C 8B CA 4C 63 C0 4C 8B D9 78 42";
}
