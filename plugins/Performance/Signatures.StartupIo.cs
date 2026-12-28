using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the file logger's buffer (BufferedLogger) ----

    /// <summary>
    /// CFileLogger::Flush(logger): returns at once when the byte at +0x50 is set, else takes the logger's mutex, writes
    /// the archive out and lets the mutex go.
    /// </summary>
    [Signature] public const string FileLoggerFlush = "48 89 5C 24 10 48 89 74 24 18 57 48 83 EC 40 48 8B D9 F6 41 50 01";

    /// <summary>
    /// SVirtualFile_PHYSFS::Flush(file) -> whether it worked: the PhysFS file is at +0x10 of the virtual file, and the
    /// call is PHYSFS_flush. The class's vtable is the one holding this function in its fourth slot.
    /// </summary>
    [Signature] public const string PhysfsVirtualFileFlush = "48 83 EC 28 48 8B 49 10 E8 53 99 01 00 85 C0 0F 95 C0 48 83 C4 28 C3";
}
