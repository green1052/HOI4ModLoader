using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A scope tree's soft clear walks its children (the array at +0x18, the count at +0x24): a child with children of
/// its own is cleared the same way first, every child's counter at +0x1C is set to 0, and the children go onto the
/// tree's pool (the array at +0x30) through the game's insert, or by one copy when the pool has room for them; the
/// count is 0 at the end. A tree without children is left at once. A hard delete is the game's own.
/// </summary>
internal sealed unsafe class ScopeTreeClear
{
    [Function(CallingConventions.Microsoft)] internal delegate void ClearFn(nint self, byte hardDelete);
    /// <summary>The pool's insert at its end (pool, size, first, count) -> where the first went: the game's function, read from the clear's code.</summary>
    [Function(CallingConventions.Microsoft)] internal delegate nint AppendFn(nint pool, int size, nint first, int count);

    private const int Children = 0x18, Count = 0x24, Pool = 0x30, PoolCap = 0x38, PoolSize = 0x3C;
    private const int ChildTree = 0x10, ChildCount = 0x34, ChildReset = 0x1C;
    private IHook<ClearFn>? _clear;

    /// <summary>The pool's insert, as the clear's code calls it.</summary>
    internal static AppendFn Append = null!;

    internal void Install(Logger log)
    {
        Part.Try(log, "the scope tree's clear", () =>
        {
            var at = Sig.Find(Signatures.ScopeTreeClear);
            // The last call of the clear (mov edx,[rdi+3Ch] before it) is the pool's insert.
            var call = (byte*)at + 0xC6;
            if (*call != 0xE8) throw new InvalidOperationException("the pool's insert is not where it was expected");
            Append = Patches.Function<AppendFn>((nint)(call + 5 + *(int*)(call + 1)));
            _clear = Patches.Hook<ClearFn>(at, Clear);
        });
    }

    private void Clear(nint self, byte hardDelete)
    {
        if (hardDelete != 0) _clear!.OriginalFunction(self, hardDelete);
        else Soft((byte*)self);
    }

    /// <summary>Clears the tree at <paramref name="self"/> the soft way, its children's subtrees first; nothing to do without children.</summary>
    internal static void Soft(byte* self)
    {
        var count = *(int*)(self + Count);
        if (count <= 0) return;
        var children = *(byte***)(self + Children);
        for (var i = 0; i < count; i++)
        {
            var child = children[i];
            if (*(int*)(child + ChildCount) > 0) Soft(child + ChildTree);
            *(int*)(child + ChildReset) = 0;
        }

        var pool = *(byte**)(self + Pool);
        var capacity = *(int*)(self + PoolCap);
        var size = *(int*)(self + PoolSize);
        if (pool != null && size >= 0 && capacity >= size && capacity - size >= count)
        {
            Buffer.MemoryCopy((byte*)children, pool + 8L * size, (nuint)(8L * count), (nuint)(8L * count));
            *(int*)(self + PoolSize) = size + count;
        }
        else Append((nint)(self + Pool), size, (nint)children, count);
        *(int*)(self + Count) = 0;
    }
}
