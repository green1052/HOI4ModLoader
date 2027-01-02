using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// CGraphics::Render2dTree: what a window's tree of 2D nodes draws, which of them the mouse is over and which are
/// overlays. The game walks the tree a level at a time, evaluating each node from its parent's place, scale and
/// clipping; a level of 12 or more new nodes is evaluated through the parallel patterns library, whose tasks and
/// waits cost more than the evaluations themselves. Here the walk is the game's own in one thread, in the order of
/// its small levels, and the evaluation of a node and the final pass that fill the three lists are the game's
/// functions: the same evaluations with the same arguments, and the same lists.
/// </summary>
internal sealed unsafe class RenderTree
{
    [Function(CallingConventions.Microsoft)] internal delegate void RenderFn(nint gfx, nint initPos, nint root, nint initClip, nint outRender, nint outHit, nint outOverlay, float initScale);

    /// <summary>
    /// The game's evaluation of one node: its place and scale (read and written through <c>posScale</c>) and its
    /// clipping rectangle from its parent's, its flags back (1 drawn, 2 overlay, 4 under the mouse, 8 has children
    /// to walk, 0x10 has a clipping rectangle).
    /// </summary>
    [Function(CallingConventions.Microsoft)] internal delegate byte EvalFn(nint node, byte mode, nint viewport, nint guiScale, nint mouse, byte guiFlag, nint parentClip, nint posScale, nint clip);

    [Function(CallingConventions.Microsoft)] internal delegate void EmitFn(nint context, int index);

    /// <summary>One node of the walk: the node, its parent's and first child's places in it, its place and scale, its clipping rectangle and its flags.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Entry
    {
        internal byte* Node;
        internal int Parent, FirstChild;
        internal float X, Y, Scale;
        internal fixed int Clip[4];
        internal byte Flags;
    }

    /// <summary>What the final pass fills, from the walk's nodes: the three lists, each null when not asked for.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Lists { internal Entry* Entries; internal nint Render, Hit, Overlay; }

    private const int ViewportAt = 0x178, GuiScaleAt = 0x1D8, MouseAt = 0x40, GuiFlagAt = 0x11;
    private const int ChildrenAt = 0xD0, ChildCountAt = 0xDC, HasChildren = 8, HasClip = 0x10;
    private const int First = 1024;

    private static Entry* _entries;
    private static int _capacity;

    private IHook<RenderFn>? _render;

    internal void Install(Logger log) => Part.Try(log, "the GUI tree's render", () =>
    {
        var at = Sig.Find(Signatures.Render2dTree);
        var (eval, emit, guiSlot) = Read(at);
        _render = Patches.Hook<RenderFn>(at, Detour(Patches.Function<EvalFn>(eval), Patches.Function<EmitFn>(emit), guiSlot));
    });

    /// <summary>
    /// Where the render reads its three helpers: the evaluation is the first call of the function, the final pass
    /// its last, and the GUI's global slot is the pointer the function loads at its start.
    /// </summary>
    internal static (nint Eval, nint Emit, nint GuiSlot) Read(nint at)
    {
        Expect(at + 0x48, [0x48, 0x8B, 0x05]); // mov rax,[rip+disp32]: the GUI's global slot
        Expect(at + 0xDE, [0xE8]);              // call: the evaluation of the root
        Expect(at + 0x41E, [0xE8]);             // call: the final pass
        return (Callee(at + 0xDE), Callee(at + 0x41E), at + 0x4F + *(int*)(at + 0x4B));
    }

    /// <summary>The render in place of the game's, with the game's evaluation and final pass and the GUI's global slot.</summary>
    internal static RenderFn Detour(EvalFn eval, EmitFn emit, nint guiSlot) =>
        (gfx, initPos, root, initClip, outRender, outHit, outOverlay, initScale) =>
            Walk(eval, emit, (byte*)guiSlot, gfx, initPos, root, initClip, outRender, outHit, outOverlay, initScale);

    /// <summary>
    /// The game's walk, level by level: the root is evaluated from the initial place, scale and clipping; then every
    /// node with children to walk puts them into the next level with its own place and scale, and the new level is
    /// evaluated in turn, each node from its parent's clipping rectangle where the parent has one. The final pass
    /// then fills the lists from the walk's nodes. <paramref name="guiSlot"/> is the address of the game's pointer to
    /// the GUI, not the GUI itself.
    /// </summary>
    internal static void Walk(EvalFn eval, EmitFn emit, byte* guiSlot, nint gfx, nint initPos, nint root, nint initClip, nint outRender, nint outHit, nint outOverlay, float initScale)
    {
        // What an evaluation asks of the graphics, copied as the game copies them: the view's size, the GUI's scale and the mouse's place.
        var view = stackalloc long[3];
        view[0] = *(long*)(gfx + ViewportAt);
        view[1] = *(long*)(gfx + GuiScaleAt);
        view[2] = *(long*)(gfx + MouseAt);
        var viewport = (nint)view;
        var guiScale = (nint)(view + 1);
        var mouse = (nint)(view + 2);
        var mode = (byte)((outHit != 0 ? 2 : 0) | (outOverlay != 0 ? 1 : 0));
        var guiFlag = (*(byte**)guiSlot)[GuiFlagAt];

        var entries = Room(1);
        entries[0].Node = (byte*)root;
        entries[0].X = ((float*)initPos)[0];
        entries[0].Y = ((float*)initPos)[1];
        entries[0].Scale = initScale;
        var rootPos = &entries[0].X;
        entries[0].Flags = eval(root, mode, viewport, guiScale, mouse, guiFlag, initClip, (nint)rootPos, (nint)entries[0].Clip);

        var levelBegin = 0;
        var levelEnd = 1;
        while (levelBegin != levelEnd)
        {
            var next = levelEnd;
            for (var i = levelBegin; i < levelEnd; i++)
            {
                if ((entries[i].Flags & HasChildren) == 0) continue;
                var node = entries[i].Node;
                var count = *(int*)(node + ChildCountAt);
                if (count <= 0) continue;
                next = unchecked(next + count);
                entries = Room(next);
                entries[i].FirstChild = unchecked(next - count);
                var children = *(byte***)(node + ChildrenAt);
                for (var k = 0; k < count; k++)
                {
                    entries[next - count + k] = new Entry { Node = children[k], Parent = i, X = entries[i].X, Y = entries[i].Y, Scale = entries[i].Scale };
                }
            }
            for (var j = levelEnd; j < next; j++)
            {
                var parent = entries[j].Parent;
                var clip = (entries[parent].Flags & HasClip) != 0 ? (nint)entries[parent].Clip : 0;
                var pos = &entries[j].X;
                entries[j].Flags = eval((nint)entries[j].Node, mode, viewport, guiScale, mouse, guiFlag, clip, (nint)pos, (nint)entries[j].Clip);
            }
            levelBegin = levelEnd;
            levelEnd = next;
        }
        var lists = new Lists { Entries = entries, Render = outRender, Hit = outHit, Overlay = outOverlay };
        Lists* listsPtr = &lists;
        emit((nint)listsPtr, 0);
    }

    /// <summary>The walk's nodes' storage with room for <paramref name="count"/> of them: 1024 at first, then grown by half as the game grows its own.</summary>
    private static Entry* Room(int count)
    {
        if (count <= _capacity) return _entries;
        var capacity = Math.Max((int)(_capacity * 1.5f), count);
        _entries = (Entry*)NativeMemory.Realloc(_entries, (nuint)Math.Max(capacity, First) * (nuint)sizeof(Entry));
        _capacity = Math.Max(capacity, First);
        return _entries;
    }

    private static void Expect(nint at, byte[] opcode)
    {
        if (!new ReadOnlySpan<byte>((void*)at, opcode.Length).SequenceEqual(opcode))
            throw new InvalidOperationException($"the GUI tree's render is not as it was: {Convert.ToHexString(opcode)} expected at +0x{at - Sig.Find(Signatures.Render2dTree):X}");
    }

    /// <summary>The function a <c>call rel32</c> at <paramref name="at"/> calls.</summary>
    private static nint Callee(nint at) => at + 5 + *(int*)(at + 1);
}
