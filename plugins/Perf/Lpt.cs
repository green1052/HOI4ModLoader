using System.Runtime.InteropServices;

namespace Performance;

/// <summary>
/// The schedule of one parallel-for site. Its items are ranked by what each cost before (a moving average per item),
/// the costly ones first. A fast worker takes the next of the head; a slow one takes the next off the tail, and
/// only while that would not make it the last to finish. With stealing on, every worker first works through a
/// share planned for it, then takes from whoever has the most left. The work itself still runs on the game's own
/// task workers: only which item a worker takes next changes.
/// </summary>
internal sealed unsafe class Lpt
{
    internal const int MaxItems = 4096, MinItems = 9, MaxWorkers = 32;
    internal const uint FullSpeed = 256, DefaultSlowSpeed = 159;

    /// <summary>How workers take items: off both ends of the ranking, or from a planned share each, then from others.</summary>
    internal enum Mode { BothEnds, StealFromShares }

    /// <summary>What an item took on a worker, alone on its cache line: the worker that ran it writes it.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct Timing { [FieldOffset(0)] internal uint Cycles; [FieldOffset(4)] internal ushort Speed; }

    /// <summary>A worker's share of the ranking, [head, tail), alone on its cache line.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct Share { [FieldOffset(0)] internal ulong Bounds; }

    private struct Item(uint cost, uint spread, int index) : IComparable<Item>
    {
        internal readonly uint Cost = cost, Spread = spread;
        internal readonly int Index = index;
        public int CompareTo(Item other) => Cost != other.Cost ? other.Cost.CompareTo(Cost) : Index.CompareTo(other.Index); // the costliest first, the earlier item first among equals
    }

    private readonly Costs _costs = new();
    private readonly Timing[] _timing = new Timing[MaxItems];
    private readonly Share[] _shares = new Share[MaxWorkers];
    private readonly int[] _item = new int[MaxItems], _shareOrder = new int[MaxItems];
    private readonly nint[] _keys = new nint[MaxItems];
    private readonly uint[] _cost = new uint[MaxItems], _spread = new uint[MaxItems];
    private readonly ulong[] _prefixCost = new ulong[MaxItems + 1], _prefixSpread = new ulong[MaxItems + 1], _sharePrefixCost = new ulong[MaxItems + 1];
    private readonly byte[] _shareOf = new byte[MaxItems], _trial = new byte[MaxItems];
    private readonly Item[] _ranked = new Item[MaxItems];

    private ulong _bounds;        // what is left of the ranking: its head in the low half, its tail in the high
    private int _active;          // 1 from Begin to End
    private bool _ready; // read and written through Volatile
    private int _count;
    private nint _token;
    private uint _fast = 4, _slow, _slowSpeed; // no layout known yet: four alike
    private Mode _mode, _activeMode;
    private uint _workerCount;

    /// <summary>The layout the shares are planned for: <paramref name="fast"/> workers of full speed, <paramref name="slow"/> of <paramref name="slowSpeed"/> (256: as fast).</summary>
    internal void Layout(uint fast, uint slow, uint slowSpeed = DefaultSlowSpeed)
    {
        _fast = fast > 0 ? fast : 1;
        _slow = slow;
        _slowSpeed = slowSpeed is > 0 and <= FullSpeed ? slowSpeed : DefaultSlowSpeed;
    }

    internal Mode Taking { get => _mode; set => _mode = value; }

    private uint Fast => _fast != 0 ? _fast : 4;
    private uint Slow => _fast != 0 ? _slow : 4;
    private uint SlowSpeed => _slowSpeed != 0 ? _slowSpeed : DefaultSlowSpeed;

    /// <summary>
    /// A parallel-for over <paramref name="count"/> items with these <paramref name="keys"/> starts here: its items
    /// are ranked, and from now on the worker hooks take items in that order. False when another one is running in
    /// this site (the callers then run the game's own schedule).
    /// </summary>
    internal bool Begin(int count, nint token, nint* keys)
    {
        if (count < MinItems || count > MaxItems || keys == null) return false;
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0) return false;

        var unordered = 0;
        for (var i = 0; i < count; i++)
        {
            _costs.Of(keys[i], out var cost, out var spread);
            _ranked[i] = new Item(cost, spread, i);
            if (i > 0 && cost > _ranked[i - 1].Cost) unordered++;
        }
        // Nearly ordered: a few items move into place. Otherwise a full sort.
        if (unordered > 0 && unordered <= (count >> 3) + 4)
            for (var i = 1; i < count; i++)
            {
                var item = _ranked[i];
                var j = i;
                for (; j > 0 && item.CompareTo(_ranked[j - 1]) < 0; j--) _ranked[j] = _ranked[j - 1];
                _ranked[j] = item;
            }
        else if (unordered > 0) Array.Sort(_ranked, 0, count);

        _prefixCost[0] = _prefixSpread[0] = 0;
        for (var place = 0; place < count; place++)
        {
            var item = _ranked[place];
            _item[place] = item.Index;
            _keys[place] = keys[item.Index];
            _cost[place] = item.Cost;
            _spread[place] = item.Spread;
            _timing[place] = new Timing { Speed = (ushort)FullSpeed };
            _prefixCost[place + 1] = _prefixCost[place] + item.Cost;
            _prefixSpread[place + 1] = _prefixSpread[place] + item.Spread;
        }
        _activeMode = _mode;
        if (_activeMode == Mode.StealFromShares) Plan(count);
        else _workerCount = 0;
        _count = count;
        _token = token;
        Interlocked.Exchange(ref _bounds, (ulong)(uint)count << 32);
        Volatile.Write(ref _ready, true); // the ranking is complete before any worker sees it
        return true;
    }

    /// <summary>The parallel-for is over: what its items cost this time is remembered.</summary>
    internal void End()
    {
        Volatile.Write(ref _ready, false);
        for (var place = 0; place < _count; place++)
        {
            var cycles = _timing[place].Cycles;
            if (cycles != 0) _costs.Learn(_keys[place], cycles, _timing[place].Speed);
        }
        Volatile.Write(ref _active, 0);
    }

    /// <summary>Whether a worker's task belongs to the parallel-for running here (the same item count and capture).</summary>
    internal bool IsRunning(int count, nint token) =>
        Volatile.Read(ref _ready) && Volatile.Read(ref _count) == count && Volatile.Read(ref _token) == token;

    /// <summary>
    /// The next item for worker number <paramref name="worker"/> (0 when it takes off both ends): its place in the
    /// ranking, or -1 when none is left for it.
    /// </summary>
    internal int Take(int worker, bool slow) =>
        _mode == Mode.StealFromShares ? TakeFromShare(worker, slow, 0) : slow ? TakeEnd(true, true, 0) : TakeEnd(false, false, 0);

    internal int ItemAt(int place) => _item[place];
    internal uint Estimated(int place) => _cost[place];

    /// <summary>An item took <paramref name="cycles"/> on a core of speed <paramref name="speed"/> (256: a fast one).</summary>
    internal void Took(int place, ulong cycles, uint speed)
    {
        _timing[place].Cycles = cycles > uint.MaxValue ? uint.MaxValue : (uint)cycles;
        _timing[place].Speed = speed != 0 ? speed > ushort.MaxValue ? ushort.MaxValue : (ushort)speed : (ushort)FullSpeed;
    }

    /// <summary>What items cost is forgotten when no parallel-for is running here.</summary>
    internal void Forget()
    {
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0) return;
        _costs.Forget();
        Volatile.Write(ref _active, 0);
    }

    // ---- off both ends: the head for the fast workers, the tail for the slow ones ----

    private int TakeEnd(bool fromTail, bool guarded, uint slowSpeed)
    {
        if (_activeMode == Mode.StealFromShares) return TakeFromShare(0, fromTail, SlowSpeed);
        for (var current = Volatile.Read(ref _bounds); ;)
        {
            var head = (uint)current;
            var tail = (uint)(current >> 32);
            if (head >= tail) return -1;
            var place = fromTail ? tail - 1 : head;
            if (guarded && !Fits(_cost[place], _spread[place], _prefixCost[tail] - _prefixCost[head], slowSpeed != 0 ? slowSpeed : SlowSpeed, Fast, Slow)) return -1;
            var next = fromTail ? (ulong)(tail - 1) << 32 | head : (ulong)tail << 32 | (head + 1);
            var seen = Interlocked.CompareExchange(ref _bounds, next, current);
            if (seen == current) return (int)place;
            current = seen;
        }
    }

    /// <summary>
    /// Whether a slow core may take an item now without being the last to finish: the item (and its usual spread)
    /// would take no longer on it than all the work still queued takes over every worker together.
    /// </summary>
    internal static bool Fits(uint cost, uint spread, ulong left, uint slowSpeed, uint fast, uint slow)
    {
        if (cost == 0 && spread == 0) return true;
        if (left == 0) return true;
        var speed = slowSpeed != 0 ? slowSpeed : DefaultSlowSpeed;
        var all = fast * FullSpeed + slow * speed;
        var together = left * FullSpeed / (all != 0 ? all : FullSpeed);
        return (cost + ((spread * 25 + 4) >> 3)) * FullSpeed / speed <= together;
    }

    // ---- planned shares, then stealing ----

    private int TakeFromShare(int worker, bool slow, uint slowSpeed)
    {
        if (_activeMode != Mode.StealFromShares) return slow ? TakeEnd(true, true, slowSpeed) : TakeEnd(false, false, 0);
        var workers = (int)_workerCount;
        if (workers == 0) return -1;
        var mine = worker % workers;
        var own = TakeOwn(mine);
        if (own >= 0) return own;
        var speed = slowSpeed != 0 ? slowSpeed : SlowSpeed;

        if (!slow)
        {
            // A fast worker whose share is done takes from the share with the most work left (the most items among equals).
            for (; ; )
            {
                var best = workers;
                ulong mostLeft = 0;
                uint mostCount = 0;
                for (var step = 1; step < workers; step++)
                {
                    var other = (mine + step) % workers;
                    var bounds = Volatile.Read(ref _shares[other].Bounds);
                    var head = (uint)bounds;
                    var tail = (uint)(bounds >> 32);
                    if (head >= tail) continue;
                    var left = _sharePrefixCost[tail] - _sharePrefixCost[head];
                    if (best == workers || left > mostLeft || (left == mostLeft && tail - head > mostCount)) { best = other; mostLeft = left; mostCount = tail - head; }
                }
                if (best == workers) return -1;
                var stolen = TakeOwn(best);
                if (stolen >= 0) return stolen;
            }
        }

        var leftEverywhere = LeftInShares();
        for (var step = 1; step < workers; step++)
        {
            var other = (mine + step) % workers;
            for (var current = Volatile.Read(ref _shares[other].Bounds); ;)
            {
                var head = (uint)current;
                var tail = (uint)(current >> 32);
                if (head >= tail) break;
                var place = tail - 1;
                var item = _shareOrder[place];
                if (!Fits(_cost[item], _spread[item], leftEverywhere, speed, Fast, Slow)) break;
                var seen = Interlocked.CompareExchange(ref _shares[other].Bounds, (ulong)place << 32 | head, current);
                if (seen == current) return item;
                current = seen;
            }
        }
        return -1;
    }

    private int TakeOwn(int share)
    {
        for (var current = Volatile.Read(ref _shares[share].Bounds); ;)
        {
            var head = (uint)current;
            var tail = (uint)(current >> 32);
            if (head >= tail) return -1;
            var seen = Interlocked.CompareExchange(ref _shares[share].Bounds, (ulong)tail << 32 | (head + 1), current);
            if (seen == current) return _shareOrder[head];
            current = seen;
        }
    }

    private ulong LeftInShares()
    {
        ulong left = 0;
        for (var share = 0; share < _workerCount; share++)
        {
            var bounds = Volatile.Read(ref _shares[share].Bounds);
            var (head, tail) = ((uint)bounds, (uint)(bounds >> 32));
            if (head < tail && tail <= MaxItems) left += _sharePrefixCost[tail] - _sharePrefixCost[head];
        }
        return left;
    }

    /// <summary>
    /// Deals the ranked items out to the workers: each to the one that would finish it soonest, speed taken into
    /// account. Then, when the latest finish could be earlier, up to seven rounds of looking for a deal that keeps
    /// every worker under a lower ceiling.
    /// </summary>
    private void Plan(int count)
    {
        var fast = (int)Math.Min(Fast, MaxWorkers);
        var slow = (int)Math.Min(Slow, MaxWorkers - fast);
        var workers = fast + slow;
        if (workers == 0) workers = 1;
        _workerCount = (uint)workers;

        Span<ulong> speed = stackalloc ulong[MaxWorkers], load = stackalloc ulong[MaxWorkers];
        var speedSum = 0ul;
        for (var w = 0; w < workers; w++) speedSum += speed[w] = w < fast ? FullSpeed : SlowSpeed;
        var latest = 0ul;
        for (var place = 0; place < count; place++)
        {
            var cost = (ulong)(_cost[place] > 0 ? _cost[place] : 1);
            var soonest = 0;
            var soonestFinish = ulong.MaxValue;
            for (var w = 0; w < workers; w++)
            {
                var finish = (load[w] + cost) * FullSpeed / speed[w];
                if (finish < soonestFinish) { soonestFinish = finish; soonest = w; }
            }
            load[soonest] += cost;
            _shareOf[place] = (byte)soonest;
            if (soonestFinish > latest) latest = soonestFinish;
        }

        // No ceiling below the largest item or the even split can work: only between that and the current deal.
        var total = _prefixCost[count];
        if (total == 0 || latest == 0) { LayOut(count, workers); return; }
        var low = Math.Max((total * FullSpeed + speedSum - 1) / speedSum, _cost[0]);
        if (low >= latest) { LayOut(count, workers); return; }
        Span<ulong> ceiling = stackalloc ulong[MaxWorkers], trialLoad = stackalloc ulong[MaxWorkers];
        for (var round = 0; round < 7 && low < latest; round++)
        {
            var middle = low + ((latest - low) >> 1);
            var fits = true;
            for (var w = 0; w < workers; w++) { ceiling[w] = middle * speed[w] / FullSpeed; trialLoad[w] = 0; }
            for (var place = 0; place < count && fits; place++)
            {
                var cost = _cost[place];
                var to = workers;
                for (var w = 0; w < workers; w++)
                    if (trialLoad[w] + cost <= ceiling[w]) { to = w; break; }
                if (to == workers) fits = false;
                else { trialLoad[to] += cost; _trial[place] = (byte)to; }
            }
            if (fits) { latest = middle; Array.Copy(_trial, _shareOf, count); }
            else low = middle + 1;
        }
        LayOut(count, workers);
    }

    /// <summary>Each worker's share is a run of places in the ranking, in ranking order; fast workers' first.</summary>
    private void LayOut(int count, int workers)
    {
        Span<uint> counts = stackalloc uint[MaxWorkers], next = stackalloc uint[MaxWorkers];
        for (var place = 0; place < count; place++) counts[_shareOf[place]]++;
        var cursor = 0u;
        for (var w = 0; w < workers; w++)
        {
            next[w] = cursor;
            Volatile.Write(ref _shares[w].Bounds, (ulong)(cursor + counts[w]) << 32 | cursor);
            cursor += counts[w];
        }
        for (var place = 0; place < count; place++) _shareOrder[next[_shareOf[place]]++] = place;
        _sharePrefixCost[0] = 0;
        for (var place = 0; place < count; place++) _sharePrefixCost[place + 1] = _sharePrefixCost[place] + _cost[_shareOrder[place]];
    }

    /// <summary>
    /// What each item cost before, by key, in a fixed table of <c>8192</c> places: a moving average and how much
    /// samples vary around it. One thread reads and writes it: the one that dispatches the parallel-for.
    /// </summary>
    internal sealed class Costs
    {
        private const int Places = 8192, Tries = 16;

        private readonly nint[] _keys = new nint[Places];
        private readonly uint[] _cost = new uint[Places], _spread = new uint[Places];
        private readonly ushort[] _drift = new ushort[Places]; // how many of the last samples were far above the average (low byte) and far below it (high byte)

        internal void Forget()
        {
            Array.Clear(_keys);
            Array.Clear(_cost);
            Array.Clear(_spread);
            Array.Clear(_drift);
        }

        /// <summary>The last known cost of <paramref name="key"/> (as on a fast core), 0 for an item never seen.</summary>
        internal void Of(nint key, out uint cost, out uint spread)
        {
            cost = spread = 0;
            if (key == 0) return;
            for (uint tries = 0, at = Place(key); tries < Tries; tries++, at = (at + 1) & (Places - 1))
            {
                var stored = _keys[at];
                if (stored == key) { cost = _cost[at]; spread = _spread[at]; return; }
                if (stored == 0) return;
            }
        }

        /// <summary>
        /// An item took <paramref name="cycles"/> on a core of speed <paramref name="speed"/> (256: a fast one). The
        /// average moves an eighth of the way towards the sample, counted no lower than a quarter and no higher than
        /// three times the old average. A sample more than twice the usual spread away, on the same side six times
        /// in a row, becomes the new average.
        /// </summary>
        internal void Learn(nint key, uint cycles, uint speed = FullSpeed)
        {
            if (key == 0 || cycles == 0) return;
            var scaled = ((ulong)cycles * (speed != 0 ? speed : FullSpeed) + 128) >> 8;
            if (scaled == 0) scaled = 1;
            if (scaled > uint.MaxValue) scaled = uint.MaxValue;
            var sample = (uint)scaled;

            var first = Place(key);
            for (uint tries = 0, at = first; tries < Tries; tries++, at = (at + 1) & (Places - 1))
            {
                var stored = _keys[at];
                if (stored == key)
                {
                    var previous = _cost[at];
                    if (previous == 0) { _cost[at] = sample; _spread[at] = 0; _drift[at] = 0; return; }
                    var distance = sample >= previous ? sample - previous : previous - sample;
                    var scale = Math.Max(_spread[at] * 5 / 4, previous / 8 | 1);
                    var z = (ulong)distance * 16 / scale;
                    var far = z > 16 ? (uint)Math.Min(z - 16, 16) : 0u;
                    var above = (byte)_drift[at];
                    var below = (byte)(_drift[at] >> 8);
                    if (sample >= previous)
                    {
                        above = far > 0 ? (byte)Math.Min(above + far, 255) : (byte)(above >> 1);
                        below >>= 1;
                    }
                    else
                    {
                        below = far > 0 ? (byte)Math.Min(below + far, 255) : (byte)(below >> 1);
                        above >>= 1;
                    }
                    if (above >= 48 || below >= 48) { _cost[at] = sample; _spread[at] = sample >> 3; _drift[at] = 0; return; }
                    _drift[at] = (ushort)(above | below << 8);
                    var spread = ((ulong)_spread[at] * 7 + distance) >> 3;
                    _spread[at] = spread > uint.MaxValue ? uint.MaxValue : (uint)spread;
                    var low = previous >> 2;
                    if (low == 0) low = 1;
                    var cost = ((ulong)previous * 7 + Math.Clamp(scaled, low, (ulong)previous * 3)) >> 3;
                    _cost[at] = cost > uint.MaxValue ? uint.MaxValue : (uint)cost;
                    return;
                }
                if (stored == 0) { _keys[at] = key; _cost[at] = sample; _spread[at] = 0; _drift[at] = 0; return; }
            }
            _keys[first] = key; // the place and the fifteen after it are taken: the item replaces whatever sits at its own place
            _cost[first] = sample;
            _spread[first] = 0;
            _drift[first] = 0;
        }

        // murmur3's finalizer's low bits: pointers aligned to 16 or 4096 bytes spread out evenly.
        private static uint Place(nint key)
        {
            var x = (ulong)key;
            x ^= x >> 33;
            x *= 0xFF51AFD7ED558CCD;
            x ^= x >> 33;
            return (uint)x & (Places - 1);
        }
    }

    /// <summary>
    /// How fast the slow cores are next to the fast ones (256), as learned from the items that ran there: each
    /// measurement moves it a sixteenth of the way.
    /// </summary>
    internal sealed class SlowCoreSpeed
    {
        private int _speed = (int)DefaultSlowSpeed;

        /// <summary>The slow cores' speed, 256 being a fast core's.</summary>
        internal uint Now => (uint)Volatile.Read(ref _speed);

        /// <summary>An item expected to take <paramref name="estimated"/> cycles (as on a fast core) took <paramref name="actual"/> on a slow one.</summary>
        internal void Measure(uint estimated, ulong actual)
        {
            if (estimated < 256 || actual < 256) return;
            var ratio = Math.Clamp(((ulong)estimated << 8) / actual, 64, (ulong)FullSpeed);
            var previous = (uint)Volatile.Read(ref _speed);
            var next = (uint)((previous * 15 + ratio + 8) >> 4);
            if (next != previous) Volatile.Write(ref _speed, (int)next);
        }
    }
}
