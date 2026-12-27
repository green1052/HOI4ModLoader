using System.Runtime.InteropServices;
using HOI4ModLoader;

namespace Performance;

internal static unsafe partial class TriggerJit
{
    private const int MostFlatten = 4, MostEdges = 256;
    private const ushort NoNode = 0xFFFF;

    /// <summary>A trigger as the generated code sees it: the object, its vtable, and the two slots a compound trigger asks (2: may it end the trigger; 3: its answer).</summary>
    private readonly record struct Piece(nint Node, nint Vtable, nint May, nint Ask);

    /// <summary>What tells two read-only leaves of one kind apart: their kind (the vtable) and what they ask about.</summary>
    private readonly record struct LeafKey(nint Vtable, ulong Payload);

    private enum Op : byte { And, Or, Nor, Leaf }
    private enum Verdict : byte { True, False, Parts }

    private struct TreeNode
    {
        internal LeafKey Key;
        internal int Part;
        internal ushort First, Count, Cost;
        internal Op Op;
        internal bool Pure;
    }

    private struct PlanItem { internal LeafKey Key; internal int Part; internal ushort Cost; internal bool Pure, Invert, Opaque; }

    /// <summary>A compound trigger's parts: the leaves met (by number), and above each block its parts by index.</summary>
    private sealed class Tree
    {
        internal readonly TreeNode[] Nodes = new TreeNode[MostParts];
        internal readonly ushort[] Edges = new ushort[MostEdges];
        internal int Count, Used;
        internal bool Overflowed;

        internal (int Count, int Used, bool Overflowed) Mark => (Count, Used, Overflowed);

        internal void Rollback((int Count, int Used, bool Overflowed) mark) => (Count, Used, Overflowed) = mark;

        internal ushort Add(in TreeNode node)
        {
            if (Overflowed || Count >= MostParts) { Overflowed = true; return NoNode; }
            Nodes[Count] = node;
            return (ushort)Count++;
        }

        internal ushort Add(Op op, ReadOnlySpan<ushort> parts)
        {
            if (Overflowed || Count >= MostParts || parts.Length > MostEdges - Used) { Overflowed = true; return NoNode; }
            parts.CopyTo(Edges.AsSpan(Used));
            var at = Add(new TreeNode { Op = op, First = (ushort)Used, Count = (ushort)parts.Length, Pure = true });
            Used += parts.Length;
            return at;
        }
    }

    /// <summary>What a block comes to: a fixed answer, or the leaves to ask under one operation (an and, an or, a nor).</summary>
    private sealed class Plan
    {
        internal readonly PlanItem[] Items = new PlanItem[MostParts];
        internal int Count;
        internal Verdict Verdict;
        internal Op EvalOp;
        internal bool Tail, Barrier, Overflowed;
    }

    /// <summary>
    /// The compound trigger's leaves to ask, once it is certain they give what the game's loop gives: false when a
    /// part is unusable, when a block has to be asked as a whole, or when its answer is not settled before its last
    /// part with side effects. <paramref name="verdict"/> is the block's answer when it has no part left to ask.
    /// </summary>
    private static bool TryFold(nint node, byte mode, bool needsCountry, out Piece[] parts, out Verdict verdict)
    {
        parts = [];
        verdict = Verdict.False;
        if (node < 0x10000 || OnStack(node)) return false;
        var vtable = *(nint*)node;
        if (vtable < 0x10000) return false;
        var may = *(nint*)(vtable + 0x10);
        var ask = *(nint*)(vtable + 0x18);
        if (!Host(may) || !Host(ask)) return false;
        var count = *(int*)(node + 0x14);
        if (count < 0 || count > MostParts) return false;
        var tree = new Tree();
        var pool = new Piece[MostParts];
        var pooled = 0;
        var root = Build(tree, pool, ref pooled, node, mode, 0, needsCountry);
        if (root == NoNode || tree.Overflowed) return false;
        var fold = new Fold(tree);
        if (!fold.Compute(root)) return false;
        var plan = fold.Ask(root);
        if (plan.Overflowed) return false;
        verdict = plan.Verdict;
        if (verdict != Verdict.Parts) return true;
        if (plan.Tail || plan.Count > MostParts) return false;
        // A nor with one leaf asks it as an and, its answer the other way round; every other plan asks its leaves straight.
        var inverted = mode == 1 && plan.Count == 1 && plan.EvalOp == Op.And;
        parts = new Piece[plan.Count];
        for (var i = 0; i < plan.Count; i++)
        {
            var item = plan.Items[i];
            if (item.Opaque || item.Part >= pooled || item.Invert != inverted) return false;
            parts[i] = pool[item.Part];
        }
        return true;
    }

    /// <summary>
    /// The trigger's parts as a tree: under it each part is a leaf, except a compound trigger of the same kind, which
    /// is opened into it as far as four levels down when everything fits.
    /// </summary>
    private static ushort Build(Tree tree, Piece[] pool, ref int pooled, nint node, byte mode, int depth, bool needsCountry)
    {
        var count = *(int*)(node + 0x14);
        if (count < 0 || count > MostParts) return NoNode;
        var op = mode == 0 ? Op.And : mode == 1 ? Op.Nor : Op.Or;
        if (count == 0) return tree.Add(op, ReadOnlySpan<ushort>.Empty);
        var children = *(nint*)(node + 8);
        if (children < 0x10000) return NoNode;
        Span<ushort> nodes = stackalloc ushort[MostParts];
        var parts = (nint*)children;
        for (var i = 0; i < count; i++)
        {
            var part = parts[i];
            if (part < 0x10000 || OnStack(part)) return NoNode;
            var vtable = *(nint*)part;
            if (vtable < 0x10000) return NoNode;
            var may = *(nint*)(vtable + 0x10);
            var ask = *(nint*)(vtable + 0x18);
            if (!Host(may) || !Host(ask)) return NoNode;
            var opened = false;
            if (depth < MostFlatten && part != node && Opens(part, vtable, may, ask, mode, out var innerMode))
            {
                var innerCount = *(int*)(part + 0x14);
                var siblings = count - i;
                if (innerCount >= 0 && innerCount + siblings + 1 <= MostParts - tree.Count && innerCount + count <= MostEdges - tree.Used && innerCount + siblings <= MostParts - pooled)
                {
                    var mark = tree.Mark;
                    var inner = Build(tree, pool, ref pooled, part, innerMode, depth + 1, needsCountry);
                    if (inner != NoNode && !tree.Overflowed) { nodes[i] = inner; opened = true; }
                    else tree.Rollback(mark);
                }
            }
            if (opened) continue;
            if (pooled >= MostParts) return NoNode;
            var leaf = pooled++;
            pool[leaf] = new Piece(part, vtable, may, ask);
            var cost = Cost(pool[leaf], needsCountry, out var key);
            var node_ = tree.Add(new TreeNode { Op = Op.Leaf, Part = leaf, Key = cost > 0 ? key : default, Cost = (ushort)(cost > 0 ? cost : 16), Pure = cost > 0 });
            if (node_ == NoNode) return NoNode;
            nodes[i] = node_;
        }
        return tree.Add(op, nodes[..count]);
    }

    /// <summary>
    /// Flattens a block's tree into the leaves to ask, as far as is safe: a part that is not read-only keeps its place
    /// and nothing moves across it; two read-only leaves asking the same are asked once; two asking opposites, or an
    /// empty or block, settle the block's answer up to its last part with side effects.
    /// </summary>
    private sealed class Fold(Tree tree)
    {
        private readonly bool[] _pure = new bool[MostParts];
        private readonly ushort[] _cost = new ushort[MostParts];
        private ulong _done;
        private bool _invalid;

        /// <summary>Whether each node is read-only all the way down, and what it costs. False when the tree loops or is cut.</summary>
        internal bool Compute(ushort root)
        {
            Subtree(root, 0);
            return !_invalid;
        }

        private void Subtree(ushort u, ulong visiting)
        {
            if (u >= tree.Count) { _invalid = true; return; }
            var bit = 1UL << u;
            if ((visiting & bit) != 0) { _invalid = true; _pure[u] = false; return; }
            if ((_done & bit) != 0) return;
            var n = tree.Nodes[u];
            if (n.Op == Op.Leaf) { _pure[u] = n.Pure; _cost[u] = n.Cost; _done |= bit; return; }
            if (n.First + n.Count > tree.Used) { _invalid = true; _pure[u] = false; _cost[u] = 1; _done |= bit; return; }
            var pure = n.Pure;
            var total = (uint)n.Cost;
            var next = visiting | bit;
            for (var i = 0; i < n.Count; i++)
            {
                var c = tree.Edges[n.First + i];
                Subtree(c, next);
                if (c < tree.Count) { pure &= _pure[c]; total = Math.Min(total + _cost[c], 0xFFFF); }
                else pure = false;
            }
            _pure[u] = pure;
            _cost[u] = (ushort)total;
            _done |= bit;
        }

        /// <summary>What the block at <paramref name="root"/> comes to.</summary>
        internal Plan Ask(ushort root) => Block(root, false, 0, 0);

        // What a node stands for: itself, or (a read-only block with one part) that part, a nor's asked the other way round.
        private void Unwrap(ref ushort u, ref bool negated, ref int depth, ref ulong active)
        {
            while (u < tree.Count && depth < MostFlatten)
            {
                var n = tree.Nodes[u];
                if (!n.Pure || n.Count != 1) break;
                var c = tree.Edges[n.First];
                if (c >= tree.Count || (active & (1UL << c)) != 0) break;
                active |= 1UL << c;
                u = c;
                if (n.Op == Op.Nor) negated = !negated;
                depth++;
            }
        }

        private Plan Block(ushort raw, bool rawNegated, int depth, ulong active)
        {
            var plan = new Plan { EvalOp = Op.And };
            if (raw >= tree.Count) { plan.Overflowed = true; return plan; }
            ushort u = raw;
            var negated = rawNegated;
            var d = depth;
            var amask = active | (1UL << raw);
            Unwrap(ref u, ref negated, ref d, ref amask);
            var n = tree.Nodes[u];
            plan.Verdict = Verdict.Parts;
            if (n.Op == Op.Leaf)
            {
                plan.Items[0] = new PlanItem { Key = n.Key, Part = n.Part, Cost = n.Cost, Pure = n.Pure, Invert = negated };
                plan.Count = 1;
                plan.Barrier = !n.Pure;
                return plan;
            }
            // A block that is not read-only, or one too deep to open, is asked as a whole.
            if (!n.Pure || d >= MostFlatten && (depth > 0 || n.Count == 1))
            {
                plan.Items[0] = new PlanItem { Part = n.Part, Cost = _cost[u], Opaque = true, Pure = n.Pure && _pure[u], Invert = negated };
                plan.Count = 1;
                plan.Barrier = !plan.Items[0].Pure;
                return plan;
            }
            var op = n.Op;
            var effective = op == Op.And ? (negated ? Op.Or : Op.And) : op == Op.Or ? (negated ? Op.Nor : Op.Or) : (negated ? Op.Or : Op.Nor);
            if (n.Count == 0) { plan.Verdict = effective == Op.Or ? Verdict.False : Verdict.True; return plan; }
            plan.EvalOp = effective;
            var ended = false;
            var childDepth = depth == 0 ? d : d + 1;
            for (var i = 0; i < n.Count; i++)
            {
                Child(plan, effective, tree.Edges[n.First + i], op == Op.And && negated, childDepth, amask, ref ended);
                if (ended || plan.Overflowed) break;
            }
            Settle(plan, ended);
            return plan;
        }

        private void Child(Plan plan, Op target, ushort raw, bool rawNegated, int depth, ulong active, ref bool ended)
        {
            if (ended || plan.Overflowed) return;
            if (raw >= tree.Count || (active & (1UL << raw)) != 0) { plan.Overflowed = true; return; }
            ushort u = raw;
            var negated = rawNegated;
            var d = depth;
            var amask = active | (1UL << raw);
            Unwrap(ref u, ref negated, ref d, ref amask);
            var n = tree.Nodes[u];
            if (n.Op == Op.Leaf) { Push(plan, new PlanItem { Key = n.Key, Part = n.Part, Cost = n.Cost, Pure = n.Pure, Invert = negated }); return; }
            // An empty block holds (an and, a nor) or does not (an or).
            if (n.Pure && n.Count == 0)
            {
                var value = n.Op != Op.Or;
                if (negated) value = !value;
                if (Ends(target, value)) ended = true;
                return;
            }
            if (n.Pure && d < MostFlatten && Flattens(target, n.Op, negated, out var inverted))
            {
                for (var i = 0; i < n.Count; i++)
                {
                    Child(plan, target, tree.Edges[n.First + i], inverted, d + 1, amask, ref ended);
                    if (ended || plan.Overflowed) return;
                }
                return;
            }
            if (n.Pure && d < MostFlatten)
            {
                var sub = Block(u, negated, d + 1, amask);
                if (sub.Overflowed) { plan.Overflowed = true; return; }
                if (sub.Verdict != Verdict.Parts) { if (Ends(target, sub.Verdict == Verdict.True)) ended = true; return; }
                if (sub.Count == 1 && !sub.Tail) { Push(plan, sub.Items[0]); return; }
                // A block asked the same way as its parent, or (under an and) a nor: its leaves are the parent's own, each the other way round for the nor.
                var splice = target == Op.And ? sub.EvalOp is Op.And or Op.Nor : sub.EvalOp == Op.Or;
                if (splice)
                {
                    for (var i = 0; i < sub.Count; i++)
                    {
                        var item = sub.Items[i];
                        if (target == Op.And && sub.EvalOp == Op.Nor) item.Invert = !item.Invert;
                        if (!Push(plan, item)) return;
                    }
                    if (sub.Tail) ended = true;
                    return;
                }
                Push(plan, new PlanItem { Part = n.Part, Cost = _cost[u], Opaque = true, Pure = !sub.Barrier, Invert = negated });
                return;
            }
            Push(plan, new PlanItem { Part = n.Part, Cost = _cost[u], Opaque = true, Pure = n.Pure && _pure[u], Invert = negated });
        }

        // Whether a read-only block's parts can be asked as the parent's own, and whether each is then asked the other way round.
        private static bool Flattens(Op target, Op child, bool negated, out bool inverted)
        {
            inverted = false;
            if (target == Op.And)
            {
                if (child == Op.And && !negated) return true;
                if (child == Op.Or && negated || child == Op.Nor && !negated) { inverted = true; return true; }
                return false;
            }
            if (child == Op.Or && !negated || child == Op.Nor && negated) return true;
            if (child == Op.And && negated) { inverted = true; return true; }
            return false;
        }

        // A block ended early keeps its parts up to the last one with side effects, and then answers that way whatever
        // follows; the same when two read-only leaves ask opposites. Of two that ask the same, one goes.
        private static void Settle(Plan plan, bool ended)
        {
            if (plan.Overflowed) return;
            if (ended)
            {
                var barrier = -1;
                for (var i = 0; i < plan.Count; i++) if (!plan.Items[i].Pure) barrier = i;
                if (barrier < 0) { Fixed(plan, Early(plan.EvalOp)); return; }
                plan.Count = barrier + 1;
                plan.Tail = true;
            }
            var write = 0;
            var start = 0;
            var last = -1;
            for (var i = 0; i < plan.Count; i++)
            {
                var item = plan.Items[i];
                if (!item.Pure) { plan.Items[write++] = item; last = write - 1; start = write; continue; }
                var drop = false;
                var collide = false;
                if (!item.Opaque && item.Key.Vtable != 0)
                    for (var k = start; k < write; k++)
                    {
                        var before = plan.Items[k];
                        if (before.Opaque || before.Key != item.Key) continue;
                        if (before.Invert == item.Invert) drop = true;
                        else collide = true;
                        break;
                    }
                if (collide)
                {
                    if (last < 0) { Fixed(plan, Early(plan.EvalOp)); return; }
                    write = last + 1;
                    plan.Tail = true;
                    break;
                }
                if (!drop) plan.Items[write++] = item;
            }
            plan.Count = write;
            if (plan.Count == 0)
            {
                Fixed(plan, (plan.Tail ? plan.EvalOp == Op.Or : plan.EvalOp != Op.Or) ? Verdict.True : Verdict.False);
                return;
            }
            if (plan.Count == 1 && !plan.Tail && plan.EvalOp == Op.Nor)
            {
                plan.EvalOp = Op.And;
                plan.Items[0].Invert = !plan.Items[0].Invert;
            }
            plan.Barrier = last >= 0;
        }

        // A value ends an and when false, an or or a nor when true.
        private static bool Ends(Op op, bool value) => op == Op.And ? !value : value;

        private static Verdict Early(Op op) => op == Op.Or ? Verdict.True : Verdict.False;

        private static void Fixed(Plan plan, Verdict verdict)
        {
            plan.Verdict = verdict;
            plan.Count = 0;
            plan.Tail = false;
            plan.Barrier = false;
        }

        private static bool Push(Plan plan, PlanItem item)
        {
            if (plan.Count >= MostParts) { plan.Overflowed = true; return false; }
            plan.Items[plan.Count++] = item;
            return true;
        }
    }

    // ---- what is read-only, what it costs, and the order the parts are asked in ----

    /// <summary>
    /// What it costs the generated code to ask a leaf itself (2 a byte of the country, 24 a scan of its ideas);
    /// 0 when the leaf is not one of the eight kinds, or its ground is not there.
    /// </summary>
    private static int Cost(in Piece part, bool needsCountry, out LeafKey key)
    {
        key = default;
        var evaluation = *(nint*)(part.Vtable + 0xB0);
        if (!needsCountry || _game.GameState == 0 || _game.TagToIndex == 0 || _game.Countries == 0 || !Never(part.May) || _game.Evaluation == 0 || part.Ask != _game.Evaluation) return 0;
        if (evaluation == _game.IsMajor) { key = new LeafKey(part.Vtable, *(byte*)(part.Node + 0x58)); return 2; }
        if (evaluation == _game.Tag || evaluation == _game.OriginalTag || evaluation == _game.IsNeighbor || evaluation == _game.HasWarWith)
        {
            if (!StaticTag(part.Node, part.Vtable, out var tag)) return 0;
            key = new LeafKey(part.Vtable, tag);
            return evaluation == _game.Tag ? 4 : evaluation == _game.OriginalTag ? 5 : evaluation == _game.IsNeighbor ? 7 : 10;
        }
        if (evaluation == _game.HasGovernment)
        {
            var ideology = *(nint*)(part.Node + 0x58);
            if (ideology < 0x10000) return 0;
            key = new LeafKey(part.Vtable, (ulong)(uint)*(int*)(ideology + 8));
            return 6;
        }
        if (evaluation == _game.HasTechnology)
        {
            var technology = *(nint*)(part.Node + 0x68);
            if (technology < 0x10000 || *(byte*)(technology + 0x40) == 0) return 0;
            var id = *(int*)(technology + _game.TechnologyId);
            if (id is < 1 or > 65535) return 0;
            key = new LeafKey(part.Vtable, (uint)id);
            return 8;
        }
        if (evaluation == _game.HasIdea && _game.IdeaIsCharacter != 0)
        {
            var state = *(nint*)_game.GameState;
            if (state == 0) return 0;
            var ideas = *(nint*)(state + _game.IdeaDatabase);
            if (ideas == 0 || ((delegate* unmanaged<nint, nint, byte>)_game.IdeaIsCharacter)(ideas, part.Node + 0xA0) != 0) return 0;
            if (*(sbyte*)(part.Node + 0x198) != 1) return 0;
            var idea = *(nint*)(part.Node + 0xC8);
            if (idea < 0x10000 || *(byte*)(idea + 0x38) == 0) return 0;
            key = new LeafKey(part.Vtable, (ulong)idea);
            return 24;
        }
        return 0;
    }

    /// <summary>
    /// The tag a leaf's static target token (+0x170, read by vtable slot 23, which adds 0x170) names, from the tag
    /// manager's table. False for a dynamic token or none.
    /// </summary>
    private static bool StaticTag(nint node, nint vtable, out uint tag)
    {
        tag = 0;
        if (_game.CountryTags == 0 || _game.GameState == 0) return false;
        var manager = *(nint*)_game.CountryTags;
        if (manager == 0 || *(nint*)_game.GameState == 0) return false;
        var resolver = *(nint*)(vtable + 0xB8);
        ReadOnlySpan<byte> adds = [0x48, 0x81, 0xC1, 0x70, 0x01, 0x00, 0x00];
        if (!Host(resolver) || new ReadOnlySpan<byte>((void*)resolver, 48).IndexOf(adds) < 0) return false;
        var id = *(int*)(node + 0x170);
        if (id <= 0 || *(nint*)(node + 0x178) != 0) return false;
        var count = *(int*)(manager + 0x3C);
        var tags = *(nint*)(manager + 0x30);
        if (tags == 0 || id >= count) return false;
        tag = *(uint*)(tags + id * 4);
        return tag != 0 && tag <= 0x1FFFFFFF;
    }

    /// <summary>Whether the trigger at <paramref name="node"/> or anything under it (blocks, scripted triggers) is one of the eight leaves: then the scope's country is resolved up front.</summary>
    private static bool NeedsCountry(nint node, int depth, ref int budget)
    {
        if (node < 0x10000 || depth > MostDepth || budget == 0 || OnStack(node)) return false;
        var vtable = *(nint*)node;
        if (vtable < 0x10000) return false;
        var ask = *(nint*)(vtable + 0x18);
        var evaluation = *(nint*)(vtable + 0xB0);
        budget--;
        if (evaluation != 0 && (evaluation == _game.And || evaluation == _game.Nor || evaluation == _game.Or) && (*(uint*)(node + 0x24) & 0x800) == 0)
        {
            var count = *(int*)(node + 0x14);
            var children = *(nint*)(node + 8);
            if (count > 0 && count <= MostParts && children >= 0x10000)
                for (var i = 0; i < count && budget > 0; i++)
                    if (NeedsCountry(*(nint*)(children + i * 8), depth + 1, ref budget)) return true;
            return false;
        }
        if (evaluation == _game.Scripted && evaluation != 0 && ask == _game.Evaluation) return NeedsCountry(*(nint*)(node + 0x60), depth + 1, ref budget);
        return ask == _game.Evaluation && evaluation is not 0
            && (evaluation == _game.HasTechnology || evaluation == _game.IsNeighbor || evaluation == _game.HasWarWith || evaluation == _game.IsMajor
                || evaluation == _game.HasGovernment || evaluation == _game.OriginalTag || evaluation == _game.Tag || evaluation == _game.HasIdea);
    }

    /// <summary>Whether a part is a compound trigger of the parent's kind that can be opened into it: asked by the common evaluation, for any scope, without the game's mark.</summary>
    private static bool Opens(nint part, nint vtable, nint may, nint ask, byte parent, out byte kind)
    {
        kind = 0;
        if (!Never(may) || _game.Evaluation == 0 || ask != _game.Evaluation || !AnyScope(*(nint*)(vtable + 0x70)) || (*(uint*)(part + 0x24) & 0x800) != 0) return false;
        var evaluation = *(nint*)(vtable + 0xB0);
        if (parent == 0) { if (_game.And == 0 || evaluation != _game.And) return false; return true; }
        if (_game.Or == 0 || evaluation != _game.Or) return false;
        kind = 2;
        return true;
    }

    /// <summary>
    /// Within a run of read-only parts the dearer ones are asked later (up to twelve; more keep their order); a part
    /// with side effects keeps its place, and so does everything around it.
    /// </summary>
    private static int[] Schedule(Piece[] parts, int count, bool needsCountry)
    {
        var order = new int[count];
        var costs = new int[count];
        for (var i = 0; i < count; i++) (order[i], costs[i]) = (i, Cost(parts[i], needsCountry, out _));
        for (var at = 0; at < count;)
        {
            if (costs[at] == 0) { at++; continue; }
            var end = at + 1;
            while (end < count && costs[end] != 0) end++;
            var length = end - at;
            if (length is >= 2 and <= 12)
                foreach (var i in Enumerable.Range(at, length).OrderBy(i => costs[i])) order[at++] = i;
            at = end;
        }
        return order;
    }
}
