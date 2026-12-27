using System.Runtime.Intrinsics;
using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the heaps' sift (HeapSift): two supply heaps, the eight-byte heap and the pathfinder's 32-byte heap ----

    /// <summary>
    /// A supply heap's sift-down (heap, index) -> void: 32-byte entries (the data pointer at +0, the size at +0xC)
    /// swapped down with the child that comes out first. Two functions share every byte but the comparator they
    /// call; this one's compares the top bit of the byte at 0x1D before the int64 at 0. The match is the loop's
    /// first compare, the five bytes before the call; it is 0xD0 bytes into the function.
    /// </summary>
    [Signature] public const string SupplySiftByFlag =
        "48 03 C7 49 63 EE 4C 8D 24 0F 48 89 44 24 70 48 8B D0 48 C1 E5 05 49 8B CC E8 F2 CC FF FF";

    /// <summary>The other supply heap's sift-down: its comparator compares the int64 at 0 before the top bit of the byte at 0x1D.</summary>
    [Signature] public const string SupplySiftByDistance =
        "48 03 C7 49 63 EE 4C 8D 24 0F 48 89 44 24 70 48 8B D0 48 C1 E5 05 49 8B CC E8 C2 CB FF FF";

    /// <summary>
    /// The eight-byte heap's sift-down (heap, index) -> void: the data pointer at +0, the size at +0xC, an entry
    /// ordered by its low 32 bits as unsigned (lea r8d,[rdx*2+1]; mov rbx,rcx; mov ecx,[rcx+0xC]).
    /// </summary>
    [Signature] public const string Heap8Sift =
        "40 53 44 8D 04 55 01 00 00 00 48 8B D9 8B 49 0C 45 8D 50 01 44 3B C1 0F 8D 09 01 00 00 4C 8B 0B";

    /// <summary>
    /// The pathfinder's 32-byte heap's sift-down (heap, index) -> void: the data pointer at +0, the size at +0xC, an
    /// entry by the int64 at 0 (the greater comes out first), a bit of the byte at 0x19 and the words at 0x16 and
    /// 0x10. A supply heap with the same first bytes differs in its first jump.
    /// </summary>
    [Signature] public const string Heap32Sift =
        "48 89 5C 24 20 55 41 57 8B 41 0C 4C 8B F9 4C 63 D2 42 8D 1C 55 01 00 00 00 8D 6B 01 3B D8 0F 8D 4E 02 00 00";
}
