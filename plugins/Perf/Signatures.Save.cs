using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the save spool (SaveSpool): the PhysFS exports, by their first instructions ----

    /// <summary>
    /// The open behind PHYSFS_openWrite and PHYSFS_openAppend (name, appending) -> file handle. Both exports end in a
    /// jump to it; a save is spooled when it is opened for writing, not for appending.
    /// </summary>
    [Signature] public const string PhysfsDoOpenWrite = "40 55 41 54 41 55 41 56 41 57 48 83 EC 40 48 8D 6C 24 20 48 89 5D 58 48 89 75 60 48 89 7D 68 44 8B EA";

    /// <summary>PHYSFS_writeBytes(file, buffer, length) -> bytes written. PHYSFS_write calls it.</summary>
    [Signature] public const string PhysfsWriteBytes = "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 B8 FF FF FF FF FF FF FF 7F 49 8B D8 48 8B F2";

    /// <summary>PHYSFS_write(file, buffer, object size, object count) -> objects written. Same code as PHYSFS_read up to what follows it.</summary>
    [Signature] public const string PhysfsWrite = "40 53 48 83 EC 20 41 8B D8 45 8B C1 4C 0F AF C3 E8 1B 00 00 00 48 85 C0 7E 05 48 99 48 F7 FB 48 83 C4 20 5B C3 CC CC CC CC CC CC CC CC CC CC CC 48 89 5C 24 08";

    /// <summary>PHYSFS_read(file, buffer, object size, object count) -> objects read.</summary>
    [Signature] public const string PhysfsRead = "40 53 48 83 EC 20 41 8B D8 45 8B C1 4C 0F AF C3 E8 1B 00 00 00 48 85 C0 7E 05 48 99 48 F7 FB 48 83 C4 20 5B C3 CC CC CC CC CC CC CC CC CC CC CC 40 53 56 41 56";

    /// <summary>PHYSFS_readBytes(file, buffer, length) -> bytes read.</summary>
    [Signature] public const string PhysfsReadBytes = "40 53 56 41 56 48 83 EC 20 48 B8 FF FF FF FF FF FF FF 7F 49 8B F0 4C 8B";

    /// <summary>PHYSFS_flush(file) -> whether it worked.</summary>
    [Signature] public const string PhysfsFlush = "40 53 48 83 EC 20 80 79 08 00 48 8B D9 75 35 48 8B 51 30 4C 8B 41 28 49";

    /// <summary>PHYSFS_setBuffer(file, size) -> whether it worked.</summary>
    [Signature] public const string PhysfsSetBuffer = "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 54 41 56 41 57 48 83 EC 20 45 33 E4 48 8D 79 30";

    /// <summary>PHYSFS_eof(file) -> whether the position is past the end.</summary>
    [Signature] public const string PhysfsEof = "40 57 48 83 EC 20 80 79 08 00 74 47 48 8B 41 28 48 39 41 30 75 3D 48 89";

    /// <summary>PHYSFS_tell(file) -> the position.</summary>
    [Signature] public const string PhysfsTell = "40 53 48 83 EC 20 48 8B D9 48 8B 09 48 8B 41 28 FF D0 80 7B 08 00 48 8B";

    /// <summary>PHYSFS_seek(file, position) -> whether it worked.</summary>
    [Signature] public const string PhysfsSeek = "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 20 45 33 F6 48 8B EA 48 8B D9 44 38 71 08";

    /// <summary>PHYSFS_fileLength(file) -> the length: loads it from the handle and jumps to the driver.</summary>
    [Signature] public const string PhysfsFileLength = "48 8B 09 48 8B 41 30 48 FF E0 CC CC CC CC CC CC 40 53 48 83 EC 20 80 79";

    /// <summary>PHYSFS_close(file) -> whether it worked.</summary>
    [Signature] public const string PhysfsClose = "48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 57 48 83 EC 40 48 8B E9 E8";

    /// <summary>PHYSFS_getWriteDir() -> the folder writes go to.</summary>
    [Signature] public const string PhysfsGetWriteDir = "48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 57 48 83 EC 20 33 FF E8 45";

    /// <summary>PHYSFS_openRead(name) -> file handle.</summary>
    [Signature] public const string PhysfsOpenRead = "40 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 40 48 8D 6C 24 20 48 89 5D 70 48 8B D9 33 FF";

    /// <summary>The search for a file's real folder (name) -> its directory entry, or null. PHYSFS_exists and PHYSFS_getRealDir call it.</summary>
    [Signature] public const string PhysfsFindDir = "40 55 41 54 41 55 41 56 41 57 48 83 EC 60 48 8D 6C 24 20 48 89 5D 78 48 89 B5 80 00 00 00 48 89";

    /// <summary>PHYSFS_exists(name) -> whether there is such a file. Hooked only when the search behind it cannot be.</summary>
    [Signature] public const string PhysfsExists = "48 83 EC 28 E8 87 52 00 00 33 C9 48 85 C0 0F 95 C1 8B C1 48 83 C4 28 C3";

    /// <summary>PHYSFS_getRealDir(name) -> the folder the file is in, or null. Hooked only when the search behind it cannot be.</summary>
    [Signature] public const string PhysfsGetRealDir = "48 83 EC 28 E8 77 49 00 00 48 85 C0 74 09 48 8B 40 08 48 83 C4 28 C3";

    /// <summary>PHYSFS_delete(name) -> whether it worked.</summary>
    [Signature] public const string PhysfsDelete = "40 55 41 54 41 55 41 56 41 57 48 83 EC 40 48 8D 6C 24 20 48 89 5D 50 48 89 75 60 48 89 7D 68 4C 8B F9 33 FF E8 A7 36";

    /// <summary>PHYSFS_stat(name, out stat) -> whether it worked.</summary>
    [Signature] public const string PhysfsStat = "40 55 56 57 41 54 41 55 41 56 41 57 48 83 EC 40 48 8D 6C 24 20 48 89 5D 68 48 8B F2 48 8B F9 45 33 F6";

    /// <summary>PHYSFS_enumerate(dir, callback, data, ...) -> whether it ran to the end.</summary>
    [Signature] public const string PhysfsEnumerate = "4C 89 44 24 18 48 89 54 24 10 55 53 56 57 41 54 41 55 41 56 41 57 48 81";

    /// <summary>PHYSFS_enumerateFiles(dir) -> the names, ending in null.</summary>
    [Signature] public const string PhysfsEnumerateFiles = "48 89 5C 24 10 57 48 83 EC 30 48 8B F9 33 DB B9 08 00 00 00 48 89 5C 24";

    /// <summary>PHYSFS_deinit() -> whether it worked.</summary>
    [Signature] public const string PhysfsDeinit = "40 53 48 83 EC 20 65 48 8B 04 25 58 00 00 00 8B 0D 93 19 12 01 48 8B 1C";
}
