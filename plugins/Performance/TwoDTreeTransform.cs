using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A 2D tree's transform update puts a widget's own place (+0x80, +0x84) on its parent's and its parent's alpha on
/// its own (+0x124), writes the three to +0xC0, +0xC4, +0x90 and +0xA4 with +0xC8 cleared, then does the same for
/// every child (+0xD0, the count at +0xDC) with its own place and alpha as the parent's. The game recurses; here the
/// children's frames wait on a stack of 256, and a child that finds it full is walked by recursion from a new stack.
/// </summary>
internal sealed unsafe class TwoDTreeTransform
{
    [Function(CallingConventions.Microsoft)] internal delegate void UpdateFn(nint root, float* parentPosition, float parentAlpha);

    private const int Own = 0x80, Alpha = 0x124, Flags = 0xC8, X = 0xC0, Y = 0xC4, AlphaA = 0x90, AlphaB = 0xA4, Children = 0xD0, Count = 0xDC;
    private IHook<UpdateFn>? _update;

    internal void Install(Logger log)
    {
        Part.Try(log, "the 2D tree's transform update", () => _update = Patches.Hook<UpdateFn>(Sig.Find(Signatures.TwoDTreeTransform), Update));
    }

    private void Update(nint root, float* parentPosition, float parentAlpha)
    {
        var alpha = Apply((byte*)root, parentPosition[0], parentPosition[1], parentAlpha, out var x, out var y);
        Walk((byte*)root, x, y, alpha, stackalloc Frame[256], 0);
    }

    /// <summary>Writes a widget's place and alpha as above; its own place and alpha in <paramref name="x"/>, <paramref name="y"/> and the return.</summary>
    internal static float Apply(byte* widget, float px, float py, float parentAlpha, out float x, out float y)
    {
        x = *(float*)(widget + Own) + px;
        y = *(float*)(widget + Own + 4) + py;
        var alpha = parentAlpha * *(float*)(widget + Alpha);
        *(uint*)(widget + Flags) = 0;
        *(float*)(widget + X) = x;
        *(float*)(widget + Y) = y;
        *(float*)(widget + AlphaA) = alpha;
        *(float*)(widget + AlphaB) = alpha;
        return alpha;
    }

    internal struct Frame(byte** children, int count, float x, float y, float alpha)
    {
        internal byte** Children = children;
        internal int Count = count;
        internal float X = x, Y = y, Alpha = alpha;
    }

    /// <summary>Applies every widget under the root: a frame of children is taken from the stack, each child applied and its own children pushed.</summary>
    internal static void Walk(byte* root, float x, float y, float alpha, Span<Frame> stack, int top)
    {
        var count = *(int*)(root + Count);
        if (count > 0) stack[top++] = new Frame(*(byte***)(root + Children), count, x, y, alpha);
        while (top > 0)
        {
            var frame = stack[--top];
            for (var i = 0; i < frame.Count; i++)
            {
                if (i + 2 < frame.Count)
                {
                    Sse.Prefetch0(frame.Children[i + 2] + Own);
                    Sse.Prefetch0(frame.Children[i + 2] + X);
                }
                var child = frame.Children[i];
                var childAlpha = Apply(child, frame.X, frame.Y, frame.Alpha, out var cx, out var cy);
                var childCount = *(int*)(child + Count);
                if (childCount > 0)
                {
                    if (top < stack.Length) stack[top++] = new Frame(*(byte***)(child + Children), childCount, cx, cy, childAlpha);
                    else Recurse(child, cx, cy, childAlpha);
                }
            }
        }
    }

    private static void Recurse(byte* child, float cx, float cy, float childAlpha)
    {
        Walk(child, cx, cy, childAlpha, stackalloc Frame[256], 0);
    }
}
