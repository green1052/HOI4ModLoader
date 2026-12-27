using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the GUI's sweep (GuiCleanup): the widgets marked for deletion ----

    /// <summary>
    /// CGui::CleanupDeletedGuiObjects(gui) -> nothing unless the byte at +0x162 is set: then the byte at +0x161 is
    /// set, the widget lists at +0x100 and +0xE8 are compacted (the second one's marked widgets destroyed through
    /// vtable slot 7 with 1), the after-step is called (call at +0x95 with the object at +0xB8) and +0x161 cleared.
    /// </summary>
    [Signature] public const string GuiCleanupDeleted =
        "40 53 48 83 EC 20 80 B9 62 01 00 00 00 48 8B D9 0F 84 ?? ?? ?? ?? 48 89 7C 24 40 33 FF 66 C7 81 61 01 00 00 01 00";
}
