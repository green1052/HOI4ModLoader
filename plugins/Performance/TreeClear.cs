using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The clear of a red-black tree whose nodes are 0x30 bytes walks it by recursion: the right subtree is erased by
/// a recursive call, the node is freed, and the walk goes left. Here the nodes are freed on the way down the left
/// branches while the right ones wait on a stack of 128, so a deep tree does not spend stack on them; a tree that
/// is already empty is left at once. The nodes go to the game's own sized delete.
/// </summary>
internal sealed unsafe class TreeClear
{
    [Function(CallingConventions.Microsoft)] internal delegate void ClearFn(nint tree);
    [Function(CallingConventions.Microsoft)] internal delegate void DeleteFn(nint node, nuint size);

    private const int Size = 8, NodeBytes = 0x30, Left = 0, Parent = 8, Right = 0x10, IsNil = 0x19, Most = 128;
    private static bool _emptyFast;
    private IHook<ClearFn>? _clear;

    /// <summary>The sized delete the nodes go to; the game's own, read from the clear's code.</summary>
    internal static DeleteFn Delete = null!;

    internal void Install(Logger log, bool iterative, bool emptyFast)
    {
        _emptyFast = emptyFast;
        if (!iterative) return;
        Part.Try(log, "the tree's clear", () =>
        {
            var at = Sig.Find(Signatures.Tree48Clear);
            // The call after mov edx,30h; mov rbx,[rbx] is the sized delete the nodes go to.
            var call = (byte*)at + 0x2B;
            Delete = Patches.Function<DeleteFn>((nint)(call + 5 + *(int*)(call + 1)));
            _clear = Patches.Hook<ClearFn>(Sig.Function(at).Begin, Clear);
        });
    }

    private static void Clear(nint tree)
    {
        var head = (byte*)*(nint*)tree;
        if (_emptyFast && *(long*)(tree + Size) == 0) return;
        var cur = *(byte**)(head + Parent);
        if (cur[IsNil] != 0) Reset(head, tree);
        else FreeAll(head, tree, cur);
    }

    /// <summary>
    /// Frees every node under <paramref name="cur"/>: down the left branches, each right one waiting on a stack of
    /// 128 (a right one more than that is freed by recursion), then makes the tree empty.
    /// </summary>
    internal static void FreeAll(byte* head, nint tree, byte* cur)
    {
        byte** stack = stackalloc byte*[Most];
        int top = 0;
        for (; ; )
        {
            while (cur[IsNil] == 0)
            {
                var left = *(byte**)(cur + Left);
                var right = *(byte**)(cur + Right);
                Sse.Prefetch0(left);
                if (right[IsNil] == 0)
                {
                    if (top < Most) stack[top++] = right;
                    else FreeDeep(right);
                }
                Delete((nint)cur, NodeBytes);
                cur = left;
            }
            if (top == 0) break;
            cur = stack[--top];
        }
        Reset(head, tree);
    }

    /// <summary>Frees a subtree the way the game does: the right subtree by recursion, the node, then the left.</summary>
    internal static void FreeDeep(byte* cur)
    {
        while (cur[IsNil] == 0)
        {
            var right = *(byte**)(cur + Right);
            var left = *(byte**)(cur + Left);
            if (right[IsNil] == 0) FreeDeep(right);
            Delete((nint)cur, NodeBytes);
            cur = left;
        }
    }

    /// <summary>Makes the tree empty: the head is its own parent and both children, and the size is 0.</summary>
    internal static void Reset(byte* head, nint tree)
    {
        *(byte**)(head + Parent) = head;
        *(byte**)(head + Left) = head;
        *(byte**)(head + Right) = head;
        *(long*)(tree + Size) = 0;
    }
}
