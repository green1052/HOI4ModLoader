using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The 2D tree's transform update on paper: every widget gets its parent's place and alpha, down a tree of three levels and down a tree wider than the frames' stack.</summary>
public class TwoDTreeTransformTests
{
    private const int Size = 0x180; // a widget's fields reach +0x128

    private static unsafe byte* Widget(byte* memory, int i, float x, float y, float alpha, byte** children = null, int count = 0)
    {
        var w = memory + Size * i;
        *(float*)(w + 0x80) = x;
        *(float*)(w + 0x84) = y;
        *(float*)(w + 0x124) = alpha;
        *(nint*)(w + 0xD0) = (nint)children;
        *(int*)(w + 0xDC) = count;
        *(uint*)(w + 0xC8) = 7;
        return w;
    }

    [Fact]
    public unsafe void EveryWidgetIsPutOnItsParentsPlaceAndAlpha()
    {
        fixed (byte* memory = new byte[Size * 8 + 0x100])
        {
            byte** roots = (byte**)(memory + Size * 7);
            var children = (byte**)(memory + Size * 7 + 0x20);
            var grandchildren = (byte**)(memory + Size * 7 + 0x50);
            var root = Widget(memory, 0, 1, 2, 0.5f, roots, 2);
            var a = Widget(memory, 1, 10, 20, 0.8f, grandchildren, 1);
            var b = Widget(memory, 2, 100, 200, 1f);
            roots[0] = a;
            roots[1] = b;
            var c = Widget(memory, 3, 1000, 2000, 0.25f);
            grandchildren[0] = c;

            // The root (1, 2; alpha 0.5) on a parent at (5, 6) with alpha 0.5: (6, 8; 0.25).
            var rootAlpha = TwoDTreeTransform.Apply(root, 5, 6, 0.5f, out var rx, out var ry);
            Assert.Equal((6f, 8f, 0.25f), (rx, ry, rootAlpha));
            Assert.Equal(0u, *(uint*)(root + 0xC8));
            Assert.Equal(6f, *(float*)(root + 0xC0));
            Assert.Equal(0.25f, *(float*)(root + 0xA4));

            TwoDTreeTransform.Walk(root, rx, ry, rootAlpha, stackalloc TwoDTreeTransform.Frame[256], 0);
            Assert.Equal((16f, 28f, 0.2f), (*(float*)(a + 0xC0), *(float*)(a + 0xC4), *(float*)(a + 0x90)));
            Assert.Equal(0.2f, *(float*)(a + 0xA4), 6);
            Assert.Equal((106f, 208f, 0.25f), (*(float*)(b + 0xC0), *(float*)(b + 0xC4), *(float*)(b + 0x90)));
            Assert.Equal((1016f, 2028f, 0.05f), (*(float*)(c + 0xC0), *(float*)(c + 0xC4), *(float*)(c + 0x90)));
            Assert.Equal(0.05f, *(float*)(c + 0xA4), 6);
            Assert.Equal(0u, *(uint*)(c + 0xC8));
            Assert.Equal(0u, *(uint*)(b + 0xC8));
        }
    }

    [Fact]
    public unsafe void ATreeWiderThanTheStackIsWalkedToo()
    {
        // A root with 300 children, each with a child of its own: the 300 frames waiting overflow the stack of 256, and the rest go the recursive way.
        const int width = 300;
        fixed (byte* memory = new byte[Size * (2 * width + 1) + 0x1400])
        {
            var roots = (byte**)(memory + Size * (2 * width + 1));
            var root = Widget(memory, 0, 0, 0, 1f, roots, width);
            for (var i = 0; i < width; i++)
            {
                var child = Widget(memory, 1 + i, 0, 0, 0.5f, roots + width + i, 1);
                var grandchild = Widget(memory, 1 + width + i, 0, 0, 0.5f);
                roots[i] = child;
                roots[width + i] = grandchild;
            }
            TwoDTreeTransform.Walk(root, 0, 0, 1f, stackalloc TwoDTreeTransform.Frame[256], 0);
            for (var i = 0; i < width; i++)
            {
                Assert.Equal(0.5f, *(float*)(memory + Size * (1 + i) + 0x90));
                Assert.Equal(0.25f, *(float*)(memory + Size * (1 + width + i) + 0x90));
                Assert.Equal(0u, *(uint*)(memory + Size * (1 + width + i) + 0xC8));
            }
        }
    }
}
