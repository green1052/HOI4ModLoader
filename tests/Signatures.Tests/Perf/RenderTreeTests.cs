using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The GUI tree's render on made-up trees: the walk asks the game's evaluation for the same nodes, with the same
/// place, scale and clipping, in the same order as a plain model of the game's own walk, and the nodes and the three
/// lists come out the same; the evaluation here is a transcription of the game's from its code, with a made-up hit
/// test in place of the node's virtual one. Also where the installed game keeps the render's two helpers, and the
/// hook's shape against native stubs.
/// </summary>
[Collection("Patches")] // with every other class that hooks through Patches: they share its bookkeeping
public unsafe class RenderTreeTests
{
    private const int NodeBytes = 0x190;

    /// <summary>One evaluation as the walk asked for it: the node, its parent's clipping rectangle (null without one), its place and scale going in, and its flags.</summary>
    private readonly record struct Call(nint Node, (int, int, int, int)? Clip, float X, float Y, float Scale, byte Flags);

    /// <summary>A made-up tree of nodes in unmanaged memory, and what the render reads of the graphics and the GUI.</summary>
    private sealed class Tree : IDisposable
    {
        private readonly List<IntPtr> _blocks = [];
        internal readonly byte* Nodes;
        internal readonly int Count;
        internal readonly byte* Gfx = null, Gui = null, InitPos = null, Dummy = null, Slot = null;
        internal int* InitClip = null;

        internal Tree(Random random, int count, int fan)
        {
            Count = count;
            Nodes = Block(NodeBytes * count);
            Gfx = Block(0x200);
            Gui = Block(0x20);
            Slot = Block(8);
            *(nint*)Slot = (nint)Gui; // the game's global slot, holding the GUI as the game's does
            InitPos = Block(8);
            InitClip = (int*)Block(16);
            Dummy = Block(0x20);
            *(int*)(Gfx + 0x178) = 1920;
            *(int*)(Gfx + 0x17C) = 1080;
            *(float*)(Gfx + 0x1D8) = 1.5f;
            *(float*)(Gfx + 0x1DC) = 1.25f;
            *(float*)(Gfx + 0x40) = (float)random.Next(1920);
            *(float*)(Gfx + 0x44) = (float)random.Next(1080);
            Gui[0x11] = (byte)random.Next(2);
            ((float*)InitPos)[0] = (float)random.Next(-50, 50);
            ((float*)InitPos)[1] = (float)random.Next(-50, 50);
            InitClip[0] = random.Next(0, 50); InitClip[1] = random.Next(0, 50); InitClip[2] = random.Next(500, 1900); InitClip[3] = random.Next(500, 1000);

            var walkers = new List<int>();
            for (var i = 0; i < count; i++)
            {
                var node = Nodes + NodeBytes * i;
                node[0x41] = (byte)random.Next(4);
                *(float*)(node + 0x80) = (float)random.Next(-200, 200);
                *(float*)(node + 0x84) = (float)random.Next(-200, 200);
                *(float*)(node + 0x124) = random.Next(4) == 0 ? 0 : (float)(random.NextDouble() * 2 - 0.5);
                node[0x138] = (byte)(i == 0 || random.Next(10) != 0 ? 1 : 0);
                node[0x144] = (byte)random.Next(2);
                *(nint*)(node + 0x148) = random.Next(3) == 0 ? 0 : (nint)Dummy;
                node[0x154] = (byte)(random.Next(4) == 0 ? 0 : 1);
                *(int*)(node + 0x158) = random.Next(0, 300); *(int*)(node + 0x15C) = random.Next(0, 300);
                *(int*)(node + 0x160) = random.Next(300, 1900); *(int*)(node + 0x164) = random.Next(300, 1000);
                *(int*)(node + 0x168) = random.Next(3);
                node[0x170] = (byte)random.Next(4);
                *(int*)(node + 0x178) = random.Next(100);
                *(int*)(node + 0x17C) = random.Next(100);
                *(int*)(node + 0x180) = random.Next(200);
                *(int*)(node + 0x184) = random.Next(200);
                // Every node but the root hangs under one of the last `fan` nodes that walk their children, so that levels are wide.
                if (i == 0 || walkers.Count == 0) { walkers.Add(i); continue; }
                var parent = walkers[Math.Max(0, walkers.Count - random.Next(1, fan + 1))];
                var parentNode = Nodes + NodeBytes * parent;
                if (*(nint*)(parentNode + 0xD0) == 0)
                {
                    *(nint*)(parentNode + 0xD0) = (nint)Block(sizeof(nint) * count);
                    *(int*)(parentNode + 0xDC) = 0;
                }
                var children = (byte**)*(nint*)(parentNode + 0xD0);
                children[(*(int*)(parentNode + 0xDC))++] = node;
                if (node[0x138] != 0) walkers.Add(i);
            }
        }

        private byte* Block(int size)
        {
            var block = (byte*)NativeMemory.AllocZeroed((nuint)size);
            _blocks.Add((nint)block);
            return block;
        }

        public void Dispose()
        {
            foreach (var block in _blocks) NativeMemory.Free((void*)block);
        }
    }

    /// <summary>The game's evaluation of a node, from its code; the node's virtual place, size and hit test are fixed stand-ins.</summary>
    private static byte Evaluate(nint nodePtr, byte mode, nint viewport, nint guiScale, nint mouse, byte guiFlag, nint parentClip, nint posScale, nint clipOut)
    {
        var node = (byte*)nodePtr;
        var view = (int*)viewport;
        var scale = (float*)guiScale;
        var m = (float*)mouse;
        var pos = (float*)posScale;
        var clip = (int*)clipOut;
        var children = node[0x138] != 0 && *(int*)(node + 0xDC) != 0;
        var visible = node[0x154] != 0;
        if (!visible && !children) return 0;

        var s = pos[2];
        var own = s;
        if (!visible && children)
        {
            var nodeScale = *(float*)(node + 0x124);
            if (MathF.Abs(nodeScale) > 0.75f) { own = nodeScale * s; pos[2] = own; }
        }
        var lx = *(float*)(node + 0x80);
        var ly = *(float*)(node + 0x84);
        var x = pos[0] + lx;
        var y = ly + pos[1];
        pos[0] = x;
        pos[1] = y;
        var ds = s - 1f;
        if (MathF.Abs(ds) > 0.75f)
        {
            if (node[0x144] != 0) { pos[0] = ds * lx + x; pos[1] = ds * ly + y; }
            else { pos[0] = (view[0] * 0.5f + lx) * ds + x; pos[1] = (ly - view[1] * 0.5f) * ds + y; }
        }
        *(float*)(node + 0x90) = own;
        *(float*)(node + 0xA4) = own;
        *(float*)(node + 0xC0) = pos[0];
        *(float*)(node + 0xC4) = pos[1];
        *(float*)(node + 0xC8) = 0f;

        byte flags = 0;
        var write = false;
        if (visible || children)
        {
            var clipMode = *(int*)(node + 0x168);
            if (clipMode == 0)
            {
                if (parentClip != 0) { Buffer.MemoryCopy((void*)parentClip, clip, 16, 16); write = true; flags = 0x10; }
            }
            else if (clipMode == 1)
            {
                Buffer.MemoryCopy(node + 0x158, clip, 16, 16);
                if (parentClip != 0)
                {
                    var parent = (int*)parentClip;
                    if (clip[0] < parent[0]) clip[0] = parent[0];
                    if (clip[1] < parent[1]) clip[1] = parent[1];
                    if (parent[2] < clip[2]) clip[2] = parent[2];
                    if (parent[3] < clip[3]) clip[3] = parent[3];
                    write = true;
                }
                flags = 0x10;
            }
        }
        var now = node[0x154] != 0;
        flags |= (byte)(children ? 8 : 0);
        if (now && write)
        {
            node[0x155] = 1;
            Buffer.MemoryCopy(clip, node + 0x158, 16, 16);
        }
        else if (!now) return flags;

        flags |= 1;
        if ((mode & 1) != 0 && *(nint*)(node + 0x148) != 0) flags |= 2;
        if ((mode & 2) == 0) return flags;
        if (node[0x41] != 0 && guiFlag == 0) return (byte)(flags | 4);
        if (*(nint*)(node + 0x148) == 0) return flags;
        var inside = true;
        if (node[0x155] != 0)
        {
            var mx = m[0] * scale[0];
            var my = m[1] * scale[1];
            var rect = (int*)(node + 0x158);
            if (rect[0] > mx || mx > rect[2] || rect[1] > my || my > rect[3]) inside = false;
        }
        if (inside)
        {
            var tx = m[0];
            var ty = m[1];
            if (MathF.Abs(pos[2] - 1f) > 0.75f)
            {
                var place = (int*)(node + 0x178);
                var size = (int*)(node + 0x180);
                tx = (tx - place[0]) / pos[2] + place[0];
                var bottom = size[1] + place[1];
                ty = (ty - bottom) / pos[2] + bottom;
            }
            var hit = node[0x170] switch { 1 => 1f, 2 => float.NaN, 3 => -0f, _ => 0f };
            if (!(hit == 0f)) flags |= 4;
        }
        return flags;
    }

    /// <summary>The evaluation with every ask written down.</summary>
    private static RenderTree.EvalFn Recording(List<Call> calls) =>
        (node, mode, viewport, guiScale, mouse, guiFlag, parentClip, posScale, clipOut) =>
        {
            var pos = (float*)posScale;
            (int, int, int, int)? parent = null;
            if (parentClip != 0) { var p = (int*)parentClip; parent = (p[0], p[1], p[2], p[3]); }
            var before = new Call(node, parent, pos[0], pos[1], pos[2], 0);
            var flags = Evaluate(node, mode, viewport, guiScale, mouse, guiFlag, parentClip, posScale, clipOut);
            calls.Add(before with { Flags = flags });
            return flags;
        };

    /// <summary>The final pass of the game's, on paper: a node's lists entries, then its children's.</summary>
    private static void Emit(RenderTree.Lists* lists, int index, List<nint> drawn, List<nint> hit, List<nint> overlay)
    {
        var entry = lists->Entries[index];
        if ((entry.Flags & 1) != 0) drawn.Add((nint)entry.Node);
        if ((entry.Flags & 4) != 0) hit.Add((nint)entry.Node);
        if ((entry.Flags & 2) != 0) overlay.Add((nint)entry.Node);
        if ((entry.Flags & 8) == 0) return;
        var end = entry.FirstChild + *(int*)(entry.Node + 0xDC);
        for (var i = entry.FirstChild; i < end; i++) Emit(lists, i, drawn, hit, overlay);
    }

    /// <summary>A plain model of the game's walk: a queue of entries a level at a time, each node evaluated once, then the pass.</summary>
    private static (List<RenderTree.Entry>, List<nint>, List<nint>, List<nint>, int Widest) Model(Tree tree, List<Call> calls, bool hit, bool overlay, float scale, int* initClip)
    {
        var eval = Recording(calls);
        var drawn = new List<nint>();
        var under = new List<nint>();
        var over = new List<nint>();
        var widest = 0;
        var view = stackalloc long[3];
        view[0] = *(long*)(tree.Gfx + 0x178);
        view[1] = *(long*)(tree.Gfx + 0x1D8);
        view[2] = *(long*)(tree.Gfx + 0x40);
        var viewport = (nint)view;
        var guiScale = (nint)(view + 1);
        var mouse = (nint)(view + 2);
        var mode = (byte)((hit ? 2 : 0) | (overlay ? 1 : 0));
        var guiFlag = tree.Gui[0x11];
        var queue = (RenderTree.Entry*)NativeMemory.AllocZeroed((nuint)(tree.Count + 1) * 0x30);
        try
        {
            queue[0].Node = tree.Nodes;
            queue[0].X = ((float*)tree.InitPos)[0];
            queue[0].Y = ((float*)tree.InitPos)[1];
            queue[0].Scale = scale;
            var rootPos = &queue[0].X;
            queue[0].Flags = eval((nint)tree.Nodes, mode, viewport, guiScale, mouse, guiFlag, (nint)initClip, (nint)rootPos, (nint)queue[0].Clip);
            var begin = 0;
            var end = 1;
            while (begin != end)
            {
                var next = end;
                for (var i = begin; i < end; i++)
                {
                    if ((queue[i].Flags & 8) == 0) continue;
                    var node = queue[i].Node;
                    var count = *(int*)(node + 0xDC);
                    var first = next;
                    next += count;
                    queue[i].FirstChild = first;
                    var children = *(byte***)(node + 0xD0);
                    for (var k = 0; k < count; k++)
                        queue[first + k] = new RenderTree.Entry { Node = children[k], Parent = i, X = queue[i].X, Y = queue[i].Y, Scale = queue[i].Scale };
                }
                for (var j = end; j < next; j++)
                {
                    var parent = queue[j].Parent;
                    var clip = (queue[parent].Flags & 0x10) != 0 ? (nint)queue[parent].Clip : 0;
                    var pos = &queue[j].X;
                    queue[j].Flags = eval((nint)queue[j].Node, mode, viewport, guiScale, mouse, guiFlag, clip, (nint)pos, (nint)queue[j].Clip);
                }
                widest = Math.Max(widest, next - end);
                begin = end;
                end = next;
            }
            var lists = new RenderTree.Lists { Entries = queue };
            Emit(&lists, 0, drawn, under, over);
            var entries = new List<RenderTree.Entry>();
            for (var i = 0; i < end; i++) entries.Add(queue[i]);
            return (entries, drawn, under, over, widest);
        }
        finally { NativeMemory.Free(queue); }
    }

    [Theory]
    [InlineData(1, 1, 4, false, false, 1f)]
    [InlineData(60, 40, 4, true, true, 1f)]
    [InlineData(300, 40, 7, true, false, 1.25f)]
    [InlineData(400, 15, 9, false, true, 0.8f)]
    [InlineData(700, 100, 3, true, true, 1.5f)]
    public void TheWalkEvaluatesTheNodesAsTheGamesWalkDoes(int count, int fan, int seed, bool hit, bool overlay, float scale)
    {
        using var tree = new Tree(new Random(seed), count, fan);
        var modelCalls = new List<Call>();
        var (expectedEntries, drawn, under, over, widest) = Model(tree, modelCalls, hit, overlay, scale, seed % 2 == 0 ? tree.InitClip : null);
        Assert.InRange(expectedEntries.Count, 1, count); // the nodes reached from the root, each evaluated exactly once
        Assert.Equal(expectedEntries.Count, modelCalls.Count);
        if (count >= 300) Assert.True(widest >= 12, $"the widest level has {widest} nodes: the game's parallel path is not exercised");

        // The walk under test: the same evaluation written down, the pass reading its entries; the entries are copied while the pass runs, as they live in its caller's frame only then.
        var calls = new List<Call>();
        var eval = Recording(calls);
        var theEntries = new RenderTree.Entry[expectedEntries.Count];
        var theDrawn = new List<nint>();
        var theUnder = new List<nint>();
        var theOver = new List<nint>();
        RenderTree.EmitFn emit = (context, index) =>
        {
            var lists = (RenderTree.Lists*)context;
            for (var i = 0; i < theEntries.Length; i++) theEntries[i] = lists->Entries[i];
            Emit(lists, index, theDrawn, theUnder, theOver);
        };
        RenderTree.Walk(eval, emit, tree.Slot, (nint)tree.Gfx, (nint)tree.InitPos, (nint)tree.Nodes, seed % 2 == 0 ? (nint)tree.InitClip : 0, 1, hit ? 1 : 0, overlay ? 2 : 0, scale);

        Assert.Equal(modelCalls, calls);
        Assert.Equal(drawn, theDrawn);
        Assert.Equal(under, theUnder);
        Assert.Equal(over, theOver);
        // What the walk writes is compared: the root's parent, a node's first child and its clipping rectangle are written only where the game writes them.
        for (var i = 0; i < expectedEntries.Count; i++)
        {
            var expected = expectedEntries[i];
            var entry = theEntries[i];
            Assert.Equal((nint)expected.Node, (nint)entry.Node);
            if (i > 0) Assert.Equal(expected.Parent, entry.Parent);
            if ((expected.Flags & 8) != 0) Assert.Equal(expected.FirstChild, entry.FirstChild);
            Assert.Equal((expected.X, expected.Y, expected.Scale), (entry.X, entry.Y, entry.Scale));
            if ((expected.Flags & 0x10) != 0) Assert.Equal(new ReadOnlySpan<int>(expected.Clip, 4).ToArray(), new ReadOnlySpan<int>(entry.Clip, 4).ToArray());
            Assert.Equal(expected.Flags, entry.Flags);
        }
    }

    [Fact]
    public void AnEntryIsWhatTheGameQueues()
    {
        Assert.Equal(0x30, sizeof(RenderTree.Entry));
        Assert.Equal(0x00, (int)Marshal.OffsetOf<RenderTree.Entry>(nameof(RenderTree.Entry.Node)));
        Assert.Equal(0x08, (int)Marshal.OffsetOf<RenderTree.Entry>(nameof(RenderTree.Entry.Parent)));
        Assert.Equal(0x0C, (int)Marshal.OffsetOf<RenderTree.Entry>(nameof(RenderTree.Entry.FirstChild)));
        Assert.Equal(0x10, (int)Marshal.OffsetOf<RenderTree.Entry>(nameof(RenderTree.Entry.X)));
        Assert.Equal(0x18, (int)Marshal.OffsetOf<RenderTree.Entry>(nameof(RenderTree.Entry.Scale)));
        Assert.Equal(0x1C, (int)Marshal.OffsetOf<RenderTree.Entry>("Clip"));
        Assert.Equal(0x2C, (int)Marshal.OffsetOf<RenderTree.Entry>(nameof(RenderTree.Entry.Flags)));
        Assert.Equal(0x20, sizeof(RenderTree.Lists));
    }

    [Fact]
    public void TheTwoHelpersAndTheGuiSlotAreWhereTheInstalledGameHasThem()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = image.FindAll(Performance.Signatures.Render2dTree)[0];
        var (eval, emit, guiSlot) = RenderTree.Read(at);
        Assert.True(image.InCode(eval, 0x100));
        Assert.True(image.InCode(emit, 0x40));
        Assert.True(image.InData(guiSlot, 8));
        Assert.Equal("40535541564881ECA000000080B93801000000", Convert.ToHexString(new ReadOnlySpan<byte>((void*)eval, 19))); // the evaluation's first instructions
        Assert.Equal("4889742410574883EC20", Convert.ToHexString(new ReadOnlySpan<byte>((void*)emit, 10)));                        // the final pass's
    }

    [Fact]
    public void TheRenderHookTakesItsEightArgumentsFromNativeCode()
    {
        var evaluation = Kernel.Executable([0xB0, 0x01, 0xC3]); // a native evaluation that says: drawn, nothing else
        var pass = Kernel.Executable([0xC3]);                   // a native final pass that does nothing
        Assert.NotEqual(0, evaluation);
        Assert.NotEqual(0, pass);
        var eval = Patches.Function<RenderTree.EvalFn>(evaluation);
        var emit = Patches.Function<RenderTree.EmitFn>(pass);
        using var tree = new Tree(new Random(3), 50, 8);
        var render = RenderTree.Detour(eval, emit, (nint)tree.Slot);
        var stub = Kernel.Executable([0xC3]);
        var previous = Patches.Owner;
        Patches.Owner = "render tree test";
        try
        {
            var hook = Patches.Hook<RenderTree.RenderFn>(stub, render);
            // Every node evaluates to "drawn": nothing has children to walk, so the pass is asked for the root only.
            ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, float, void>)stub)((nint)tree.Gfx, (nint)tree.InitPos, (nint)tree.Nodes, 0, 0, 0, 0, 1f);
            hook.Disable();
        }
        finally
        {
            Patches.Revert("render tree test");
            Patches.Owner = previous;
        }
    }
}
