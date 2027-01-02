using HOI4ModLoader;

namespace Performance;

/// <summary>
/// The update of the entity quadtree, a node at a time: a node's visibility is worked out from the camera's four
/// planes, and a node without entities (its count less one below 0) then only calls the update of its four children
/// with that visibility when there is a depth left. Two places are written. An empty node of the last depth goes
/// straight to the function's end, its visibility unworked-out. The call of an empty child of the last depth is
/// left out: it would work out the child's visibility and return. Nothing else of the game's way changes.
/// </summary>
internal sealed unsafe class QuadtreeEmpty
{
    // Where the node's place is kept and the zero the planes are compared with: mov [rbp+60h],rdx; xorps xmm8,xmm8.
    private static readonly byte[] Node = [0x48, 0x89, 0x55, 0x60, 0x45, 0x0F, 0x57, 0xC0];
    // The empty node's way: mov ebx,[rbp+528h] (the depth, one on); inc ebx; cmp ebx,[r10] (the tree's depth); jae the end.
    private static readonly byte[] Empty = [0x8B, 0x9D, 0x28, 0x05, 0x00, 0x00, 0xFF, 0xC3, 0x41, 0x3B, 0x1A, 0x73];
    // The call of one child: lea ecx,[rsi+rdi]; ... its arguments; call; then inc esi.
    private static readonly byte[] Child = [0x8D, 0x0C, 0x3E, 0x44, 0x89, 0x7C, 0x24, 0x38, 0x4C, 0x89, 0x6C, 0x24, 0x30, 0xF2, 0x44, 0x0F, 0x11, 0x4C, 0x24, 0x28, 0x4C, 0x89, 0x74, 0x24, 0x20, 0x45, 0x0F, 0xB6, 0xC8, 0x4D, 0x8B, 0xC2, 0x8B, 0xD3, 0xE8, 0xA9, 0xE5, 0xFF, 0xFF];
    private static readonly byte[] Next = [0xFF, 0xC6, 0x83, 0xFE, 0x04]; // inc esi; cmp esi,4
    private static readonly byte[] End = [0x4C, 0x8D, 0x9C, 0x24, 0xD8, 0x05, 0x00, 0x00]; // lea r11,[rsp+5D8h]: the function's end

    /// <summary>Where the two places are, and where the empty node's way ends.</summary>
    internal readonly record struct Places(nint Node, nint Child, nint End);

    internal void Install(Logger log) => Part.Try(log, "the quadtree's empty nodes", () =>
    {
        var start = Sig.Find(Signatures.QuadtreeUpdate);
        var places = Read(start, Sig.Function(start));
        _ = Patches.Asm(places.Node, Node.Length, "use64",
            "mov [rbp+60h], rdx", "xorps xmm8, xmm8",
            "mov eax, [rdx+24h]", "dec eax", "jns go_on",                 // the node's count less one: below 0 when empty
            "mov eax, [rbp+528h]", "inc eax", "cmp eax, [r10]",           // the depth one on, against the tree's depth
            $"jae go_out",
            "go_on:",
            $"mov rax, 0x{places.Node + Node.Length:X}", "jmp rax",
            "go_out:",
            $"mov rax, 0x{places.End:X}", "jmp rax");
        _ = Patches.Asm(places.Child, Child.Length, "use64",
            "mov rax, [r10+10h]", "lea ecx, [rsi+rdi]", "imul rcx, rcx, 0x30", "add rax, rcx", // the child's node
            "cmp dword [rax+24h], 1", "jge call_it",                     // with entities: the game's call
            "lea eax, [rbx+1]", "cmp eax, [r10]", "jae called",          // empty, and of the last depth: the call would only work out its visibility
            "call_it:",
            "mov [rsp+38h], r15d", "mov [rsp+30h], r13", "movsd [rsp+28h], xmm9", "mov [rsp+20h], r14",
            "movzx r9d, r8b", "mov r8, r10", "mov edx, ebx",
            $"mov rax, 0x{start:X}", "call rax",
            "called:",
            $"mov rax, 0x{places.Child + Child.Length:X}", "jmp rax");
    });

    /// <summary>
    /// The two places in the update at <paramref name="start"/>: where the node's place is kept, right before its
    /// visibility is worked out, and the call of a child in the empty node's loop; and the function's end, where the
    /// empty node of the last depth goes.
    /// </summary>
    internal static Places Read(nint start, (nint Begin, nint End) function)
    {
        var node = After(start, function.End, Node) - Node.Length;
        var empty = After(node, function.End, Empty) - Empty.Length;
        var end = empty + Empty.Length + 1 + *(sbyte*)(empty + Empty.Length); // the jae after the depth's comparison
        Expect(end, End);
        var child = After(empty, function.End, Child) - Child.Length;
        Expect(child + Child.Length, Next);
        return new Places(node, child, end);
    }

    /// <summary>
    /// Whether the update of the node at <paramref name="index"/> of a tree of <paramref name="nodes"/> (0x30 bytes
    /// each, the count at 0x24) at <paramref name="depth"/> of a tree <paramref name="maxDepth"/> deep, coming in
    /// with <paramref name="visible"/>, does nothing but work out a visibility: an empty node of the last depth.
    /// </summary>
    internal static bool Idle(int* counts, int index, int depth, int maxDepth) => counts[index] - 1 < 0 && (uint)(depth + 1) >= (uint)maxDepth;

    private static nint After(nint from, nint to, byte[] opcode)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + opcode.Length <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return from + i + opcode.Length;
        throw new InvalidOperationException($"the quadtree's update does not contain {Convert.ToHexString(opcode)}");
    }

    private static void Expect(nint at, byte[] opcode)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode)) throw new InvalidOperationException($"the quadtree's update is not as it was at 0x{at:X}: {Convert.ToHexString(opcode)} expected");
    }
}
