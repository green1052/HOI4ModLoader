namespace Performance;

internal sealed unsafe partial class TransferWindow
{
    /// <summary>
    /// Every transfer under way has a slot, by its sender's address. From the acknowledgements and the sends a slot
    /// arrives at its window (growing by one every four acknowledgements up to the most, halved by back-pressure or a
    /// stall, never below the game's 8), at the least round trip time seen, and at a bucket of chunks that may go
    /// out now. Bookkeeping only: no game memory, and the clock is passed in, in seconds.
    /// </summary>
    internal sealed class Controller
    {
        internal const int Vanilla = 8, HardMost = 128, MostStalls = 8;
        private const int Slots = 64, Ring = 64;
        // The pacing's cycle, one step per round trip: probe for bandwidth, recover, then hold.
        private static readonly double[] Gains = [1.25, 0.75, 1, 1, 1, 1, 1, 1];

        /// <summary>A transfer's slot: what it was told, and what it works out from that.</summary>
        private sealed class Slot(nint key, int total, uint window, uint tokens, double now)
        {
            internal readonly double[] Sent = new double[Ring];
            internal readonly int[] Chunk = Enumerable.Repeat(-1, Ring).ToArray(); // the chunk sent from each ring place, -1: none
            internal nint Key = key;
            internal int Total = total, Acked, Stalls;
            internal uint Window = window, Streak, Pressures;
            internal double Progress = now, LastAck = now, LastDispatch, MinRtt = 0.05, MinRttAt = now, Bandwidth, Tokens = tokens, Refill = now, GainAt = now;
            internal byte Gain;
            internal bool HasRtt, Active = true;
        }

        private readonly Slot?[] _slots = new Slot[Slots];
        private uint _most = 48, _initial = 32;
        private double _timeout = 10;
        private bool _pacing = true;

        /// <summary>The most a window may be: the setting, held to 8..128.</summary>
        internal uint Most => _most;
        /// <summary>The window a transfer starts with: the setting, held to 8..the most.</summary>
        internal uint Initial => _initial;
        /// <summary>Seconds without an acknowledgement before a stall is taken: the setting, at least 2.</summary>
        internal double Timeout => _timeout;

        /// <summary>Takes the settings, within their bounds, and forgets every transfer.</summary>
        internal void Configure(Settings settings)
        {
            _most = (uint)Math.Clamp(settings.MaxInFlight, Vanilla, HardMost);
            _initial = (uint)Math.Clamp(settings.InitialInFlight, Vanilla, (int)_most);
            _pacing = settings.Pacing;
            _timeout = settings.RetransmitTimeoutSec >= 2 ? settings.RetransmitTimeoutSec : 2;
            Array.Clear(_slots);
        }

        private int Find(nint key)
        {
            if (key == 0) return -1;
            for (var i = 0; i < Slots; i++)
                if (_slots[i] is { Active: true } slot && slot.Key == key) return i;
            return -1;
        }

        /// <summary>The transfer's slot: the one it has, or a new one (the place of the transfer that made progress longest ago when all are taken).</summary>
        private Slot Acquire(nint key, int total, double now)
        {
            var index = Find(key);
            if (index >= 0)
            {
                if (total > 0) _slots[index]!.Total = total;
                return _slots[index]!;
            }
            index = -1;
            for (var i = 0; i < Slots; i++)
                if (_slots[i] is not { Active: true }) { index = i; break; }
            if (index < 0)
            {
                index = 0;
                for (var i = 1; i < Slots; i++)
                    if (_slots[i]!.Progress < _slots[index]!.Progress) index = i;
            }
            return _slots[index] = new Slot(key, total, _initial, Math.Clamp(_initial / 2, Vanilla, 12), now);
        }

        // ---- what happens to a transfer ----

        /// <summary>A transfer begins, or begins again, with <paramref name="total"/> chunks: its window is the initial one.</summary>
        internal uint Started(nint key, int total, double now)
        {
            if (key == 0) return _initial;
            var index = Find(key);
            if (index >= 0) { _slots[index]!.Active = false; _slots[index]!.Key = 0; }
            return Acquire(key, total, now).Window;
        }

        /// <summary>The sender is gone: its slot is free.</summary>
        internal void Destroyed(nint key)
        {
            var index = Find(key);
            if (index >= 0) { _slots[index]!.Active = false; _slots[index]!.Key = 0; }
        }

        /// <summary>The transfer's window; a transfer without a slot gets one.</summary>
        internal uint Target(nint key, int total, double now) => key == 0 ? _initial : Acquire(key, total, now).Window;

        /// <summary>Chunk <paramref name="chunk"/> went out: remembered for its round trip time.</summary>
        internal void Dispatched(nint key, int chunk, double now)
        {
            if (key == 0 || chunk < 0) return;
            var index = Find(key);
            if (index < 0) return;
            var slot = _slots[index]!;
            var place = chunk & (Ring - 1);
            slot.Sent[place] = now;
            slot.Chunk[place] = chunk;
            slot.LastDispatch = now;
        }

        /// <summary>
        /// <paramref name="acked"/> chunks are acknowledged so far, <paramref name="chunk"/> the one just now (-1:
        /// not said). The window grows by one every four acknowledgements in a row; a transfer with all its chunks
        /// acknowledged is complete and loses its slot. An acknowledgment that says the same total again is no
        /// progress: the window is given back and nothing else is touched. Returns the window.
        /// </summary>
        internal uint Acknowledged(nint key, int acked, int total, double now, out bool completed, int chunk)
        {
            completed = false;
            if (key == 0) return _initial;
            var slot = Acquire(key, total, now);
            if (acked <= slot.Acked) return slot.Window;
            var delta = acked - slot.Acked;
            var elapsed = now - slot.LastAck;
            if (elapsed >= 0.005)
            {
                // The rate seen now; it only comes down slowly, so one slow moment does not spoil it.
                var rate = delta / elapsed;
                slot.Bandwidth = slot.Bandwidth > 0 ? Math.Max(slot.Bandwidth * 0.92, rate) : rate;
                slot.LastAck = now;
            }
            slot.Acked = acked;
            slot.Stalls = 0;
            var rtt = 0.0;
            if (chunk >= 0)
            {
                var place = chunk & (Ring - 1);
                if (slot.Chunk[place] == chunk && slot.Sent[place] > 0 && now > slot.Sent[place])
                {
                    rtt = now - slot.Sent[place];
                    slot.Chunk[place] = -1;
                }
            }
            else if (slot.LastDispatch > 0 && now > slot.LastDispatch) rtt = now - slot.LastDispatch;
            if (rtt >= 0.005 && rtt <= 2.0 && (!slot.HasRtt || rtt < slot.MinRtt || now - slot.MinRttAt > 10.0))
            {
                slot.MinRtt = rtt;
                slot.MinRttAt = now;
                slot.HasRtt = true;
            }
            slot.Progress = now;
            slot.Pressures = 0;
            if (total > 0 && acked >= total)
            {
                slot.Active = false;
                slot.Key = 0;
                completed = true;
                return _initial;
            }
            if (++slot.Streak >= 4)
            {
                slot.Streak = 0;
                if (slot.Window < _most) slot.Window++;
            }
            return slot.Window;
        }

        /// <summary>
        /// The network would not take a packet: the pacing starts over, and two of these in a row halve the window,
        /// never below the game's 8. Returns the window.
        /// </summary>
        internal uint Pressured(nint key, double now)
        {
            if (key == 0) return Vanilla;
            var index = Find(key);
            if (index < 0) return Vanilla;
            var slot = _slots[index]!;
            slot.Streak = 0;
            slot.Tokens *= 0.5;
            if (slot.Bandwidth > 0) slot.Bandwidth *= 0.75;
            slot.Gain = 1;
            slot.GainAt = now;
            if (++slot.Pressures >= 2 && slot.Window > Vanilla)
            {
                slot.Window = Math.Max(Vanilla, slot.Window / 2);
                slot.Pressures = 0;
            }
            return slot.Window;
        }

        /// <summary>
        /// How many of the <paramref name="desired"/> chunks may go out now: with the pacing, from a bucket filled
        /// at the window's rate over a round trip (bursting to a third of the window), yet never fewer than what the
        /// game itself would send with <paramref name="inFlight"/> out; without the pacing, all of them.
        /// </summary>
        internal uint Budget(nint key, int inFlight, uint desired, double now)
        {
            if (desired == 0) return 0;
            if (!_pacing || key == 0) return desired;
            var index = Find(key);
            if (index < 0) return desired;
            var slot = _slots[index]!;
            var rtt = Math.Clamp(slot.MinRtt, 0.005, 2.0);
            if (slot.GainAt <= 0) slot.GainAt = now;
            else if (now - slot.GainAt >= rtt)
            {
                var steps = (ulong)((now - slot.GainAt) / rtt);
                slot.Gain = (byte)((slot.Gain + steps) & 7);
                slot.GainAt = now;
            }
            var rate = Gains[slot.Gain & 7] * Math.Max(slot.Bandwidth, slot.Window / rtt);
            var burst = Math.Clamp(slot.Window / 3, Vanilla, 16);
            if (now > slot.Refill)
            {
                slot.Tokens = Math.Min(burst, slot.Tokens + (now - slot.Refill) * rate);
                slot.Refill = now;
            }
            var floor = inFlight < Vanilla ? Vanilla - (uint)Math.Max(inFlight, 0) : 0;
            var available = slot.Tokens >= 1 ? (uint)slot.Tokens : 0;
            var grant = Math.Min(desired, Math.Max(floor, available));
            if (grant > 0)
            {
                slot.Tokens = Math.Max(0, slot.Tokens - grant);
                slot.LastDispatch = now;
            }
            return grant;
        }

        /// <summary>
        /// Nothing was acknowledged for the timeout while <paramref name="inFlight"/> chunks are out and none are
        /// waiting: the window halves, and that many unacknowledged chunks are sent again; at most eight times
        /// without an acknowledgment between them. 0 when it is not time.
        /// </summary>
        internal uint Stall(nint key, int waiting, int inFlight, int acked, int total, double now)
        {
            if (key == 0 || inFlight <= 0 || total <= 0 || acked >= total) return 0;
            var index = Find(key);
            if (index < 0) return 0;
            var slot = _slots[index]!;
            if (waiting > 0 && inFlight < (int)slot.Window) return 0;
            if (slot.Stalls >= MostStalls || now - slot.Progress < _timeout) return 0;
            slot.Window = Math.Max(Vanilla, slot.Window / 2);
            slot.Streak = 0;
            slot.Progress = now;
            slot.Stalls++;
            return slot.Window;
        }

        /// <summary>The least round trip time seen for the transfer, in seconds; 50 ms before any.</summary>
        internal double MinRtt(nint key)
        {
            var index = Find(key);
            return index >= 0 ? _slots[index]!.MinRtt : 0.05;
        }

        /// <summary>How many transfers have a slot.</summary>
        internal int Active
        {
            get
            {
                var count = 0;
                foreach (var slot in _slots) if (slot is { Active: true }) count++;
                return count;
            }
        }
    }
}
