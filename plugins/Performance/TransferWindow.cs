using System.Diagnostics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A multiplayer save transfer, the host sending the save to a joining player, keeps more chunks in flight than
/// the game's eight: the window starts at 32 and climbs to 48 as acknowledgements come, halves under back-pressure
/// and when nothing is acknowledged for a while, and is refilled the moment a chunk is acknowledged instead of on
/// the next frame. The chunks and the packets are the game's own, so the other side needs nothing. While a
/// transfer runs the frame governor drops no frame, and saves are not held back.
/// </summary>
internal sealed unsafe partial class TransferWindow
{
    /// <summary>
    /// <paramref name="MaxInFlight"/> is the most chunks of a transfer in flight at once (8 to 128) and
    /// <paramref name="InitialInFlight"/> the number before any was acknowledged (8 to the most); with
    /// <paramref name="ImmediateAckRefill"/> more go out as soon as one was acknowledged; <paramref name="Pacing"/>
    /// sends them evenly instead of in bursts; a transfer with no acknowledgement for
    /// <paramref name="RetransmitTimeoutSec"/> seconds (at least 2) has its unacknowledged chunks sent again.
    /// </summary>
    internal readonly record struct Settings(bool Enabled, int MaxInFlight, int InitialInFlight, bool ImmediateAckRefill, bool Pacing, int RetransmitTimeoutSec);

    [Function(CallingConventions.Microsoft)] internal delegate void SendFn(nint sender);
    [Function(CallingConventions.Microsoft)] internal delegate void ChunkReceivedFn(nint sender, int chunk);
    [Function(CallingConventions.Microsoft)] internal delegate void StartFn(nint sender, nint chunks, byte flushSession);
    [Function(CallingConventions.Microsoft)] internal delegate nint DtorFn(nint sender, uint flags);
    [Function(CallingConventions.Microsoft)] internal delegate byte PacketFn(nint self, nint peer, nint data, int length, byte channel);

    // ---- the sender's fields ----
    private const int AckedBytes = 0x18, AckedCount = 0x24, Pending = 0x30, PendingCapacity = 0x38, PendingCount = 0x3C;
    private const int Chunks = 0x48, ChunkCount = 0x54, InFlight = 0x80, TotalChunks = 0x84, AckedTotal = 0x88, Session = 0x90, TargetPlayer = 0x98;
    private const int SessionReady = 0x3C, ChunkSize = 0x18, CommandSize = 0x50, CommandFlag = 0x1A;

    private static readonly double SecondsPerTick = 1.0 / Stopwatch.Frequency;
    private readonly Controller _control = new();
    private readonly object _gate = new();
    private Logger _log = null!;
    private Settings _cfg;
    private Action? _activity;
    private int _active;
    private IHook<SendFn>? _send;
    private IHook<ChunkReceivedFn>? _received;
    private IHook<StartFn>? _start;
    private IHook<DtorFn>? _dtor;
    private IHook<PacketFn>? _packet;
    private delegate* unmanaged<nuint, nint> _new;
    private delegate* unmanaged<nint, nint, int, nint, int, nint> _construct;
    private delegate* unmanaged<nint, nint, byte, void> _post;
    [ThreadStatic] private static bool _inSend, _backpressure; // a send loop running on this thread; the network refused its last packet

    /// <summary>
    /// Installs the send loop, or nothing when a piece of it is missing; the four that tell of transfers and the
    /// packets' back-pressure each on their own. What fails is logged and off.
    /// </summary>
    internal void Install(Settings settings, Logger log, Action? activity)
    {
        _cfg = settings;
        _log = log;
        _activity = activity;
        if (!settings.Enabled) return;
        _control.Configure(settings);
        try
        {
            var send = Sig.Find(Signatures.TransferSend);
            _new = (delegate* unmanaged<nuint, nint>)Sig.Find(Signatures.OperatorNew);
            _construct = (delegate* unmanaged<nint, nint, int, nint, int, nint>)Sig.Find(Signatures.SendChunkCtor);
            _post = (delegate* unmanaged<nint, nint, byte, void>)Sig.Find(Signatures.SessionPostCommand);
            _send = Patches.Hook<SendFn>(send, Send);
        }
        catch (Exception e) { log.Error($"transfer window: off: {e.Message}"); return; }
        Part.Try(log, "the acknowledged chunks", () => _received = Patches.Hook<ChunkReceivedFn>(Sig.Find(Signatures.TransferChunkReceived), ChunkReceived));
        Part.Try(log, "a transfer's start", () => _start = Patches.Hook<StartFn>(Sig.Find(Signatures.TransferStart), Start));
        Part.Try(log, "a transfer's end", () => _dtor = Patches.Hook<DtorFn>(Sig.Find(Signatures.TransferDtor), Destroy));
        Part.Try(log, "the packets' back-pressure", () => _packet = Patches.Hook<PacketFn>(Sig.Find(Signatures.SteamSendPacket), Packet));
        log.Info($"transfers: {_control.Initial} chunks in flight to begin with, {_control.Most} at most");
    }

    private static double Now() => Stopwatch.GetTimestamp() * SecondsPerTick;

    private void Activity() => _activity?.Invoke();

    // ---- the send loop, in place of the game's ----

    private void Send(nint sender)
    {
        if (sender == 0 || _inSend) return;
        _inSend = true;
        try { Pump(sender); }
        catch (Exception e) { _log.Once("the transfer's send loop", e); } // the game's loop is not run instead: it would send the chunks twice
        finally { _inSend = false; }
    }

    /// <summary>
    /// Sends what the window allows: up to the transfer's window's worth of chunks are in flight, the pacing may
    /// hold some back for now, and a transfer that stalled gets its unacknowledged chunks sent again.
    /// </summary>
    private void Pump(nint sender)
    {
        var total = *(int*)(sender + TotalChunks);
        var ackedTotal = *(int*)(sender + AckedTotal);
        if (total <= 0 || ackedTotal >= total) return;
        var session = *(nint*)(sender + Session);
        if (session == 0 || *(byte*)(session + SessionReady) == 0) return;
        var inFlight = (int*)(sender + InFlight);
        var pendingCount = (int*)(sender + PendingCount);
        var pending = *(int**)(sender + Pending);
        var pendingCapacity = *(int*)(sender + PendingCapacity);
        var acked = *(byte**)(sender + AckedBytes);
        var ackedCount = *(int*)(sender + AckedCount);
        var chunks = *(byte**)(sender + Chunks);
        var chunkCount = *(int*)(sender + ChunkCount);
        var target = *(int*)(sender + TargetPlayer);
        if (pending == null || acked == null || chunks == null || ackedCount <= 0 || chunkCount <= 0) return;
        if (*inFlight < 0) *inFlight = 0;

        var now = Now();
        uint requeue, window;
        lock (_gate)
        {
            window = _control.Target(sender, total, now);
            requeue = *inFlight > 0 && (*pendingCount <= 0 || *inFlight >= (int)window)
                ? _control.Stall(sender, *pendingCount, *inFlight, ackedTotal, total, now) : 0;
            if (requeue > 0) window = _control.Target(sender, total, now);
            _active = _control.Active;
        }

        // A stall: unacknowledged chunks that are not waiting go back on the pending list, as many as the window says.
        if (requeue > 0 && pendingCapacity > 0)
        {
            var scan = Math.Min(Math.Min(total, ackedCount), chunkCount);
            var current = *pendingCount > 0 ? Math.Min(*pendingCount, pendingCapacity) : 0;
            var push = Math.Min((int)requeue, pendingCapacity - current);
            byte[]? waiting = null;
            if (current > 0 && scan > 0)
            {
                waiting = new byte[scan];
                for (var j = 0; j < current; j++)
                {
                    var id = pending[j];
                    if (id >= 0 && id < scan) waiting[id] = 1;
                }
            }
            var pushed = 0;
            for (var i = scan - 1; i >= 0 && pushed < push; i--)
                if (acked[i] == 0 && (waiting == null || waiting[i] == 0))
                {
                    pending[current + pushed] = i;
                    pushed++;
                }
            if (pushed > 0)
            {
                *pendingCount = current + pushed;
                *inFlight = Math.Max(*inFlight - pushed, 0);
            }
            else if (current > 0 && *inFlight >= (int)window) *inFlight = Math.Max(*inFlight - (int)requeue, 0);
        }

        var cap = (int)window;
        var room = cap > *inFlight ? cap - *inFlight : 0;
        var available = *pendingCount > 0 ? *pendingCount : 0;
        var desired = (uint)Math.Min(room, available);
        var budget = desired;
        if (desired > 0) lock (_gate) budget = _control.Budget(sender, *inFlight, desired, now);

        var sent = false;
        for (var count = 0u; count < budget && *inFlight < cap && *pendingCount > 0;)
        {
            var top = *pendingCount - 1;
            var chunk = pending[top];
            *pendingCount = top;
            if (chunk < 0 || chunk >= ackedCount || chunk >= chunkCount) continue;
            if (acked[chunk] != 0) continue;
            var command = _new(CommandSize);
            if (command == 0)
            {
                pending[*pendingCount] = chunk;
                *pendingCount = top + 1;
                break;
            }
            var built = _construct(command, (nint)(chunks + (long)chunk * ChunkSize), chunk, sender, target);
            if (built == 0) built = command;
            *(byte*)(built + CommandFlag) = 1;
            ++*inFlight;
            count++;
            lock (_gate) _control.Dispatched(sender, chunk, Now());
            _backpressure = false;
            _post(session, built, 0);
            sent = true;
            if (_backpressure)
            {
                lock (_gate) _control.Pressured(sender, now);
                break;
            }
        }
        if (sent) Activity();
    }

    // ---- what else the game calls ----

    private void ChunkReceived(nint sender, int chunk)
    {
        var before = sender != 0 ? *(int*)(sender + AckedTotal) : 0;
        _received!.OriginalFunction(sender, chunk);
        if (sender == 0 || *(int*)(sender + AckedTotal) <= before) return; // acknowledged before: no chunk was newly acknowledged
        try
        {
            Activity();
            var total = *(int*)(sender + TotalChunks);
            var ackedTotal = *(int*)(sender + AckedTotal);
            var waiting = *(int*)(sender + PendingCount);
            var inFlight = *(int*)(sender + InFlight);
            uint window;
            lock (_gate)
            {
                window = _control.Acknowledged(sender, ackedTotal, total, Now(), out var completed, chunk);
                _active = _control.Active;
                if (completed) return;
            }
            // The acknowledged chunk's place is filled at once, not on the next frame.
            if (_cfg.ImmediateAckRefill && waiting > 0 && inFlight < (int)window) Send(sender);
        }
        catch (Exception e) { _log.Once("an acknowledged chunk", e); } // the game's own note ran already: it must not run again
    }

    private void Start(nint sender, nint chunks, byte flushSession)
    {
        _start!.OriginalFunction(sender, chunks, flushSession);
        if (sender == 0) return;
        try
        {
            var total = *(int*)(sender + TotalChunks);
            if (total <= 0) return;
            lock (_gate)
            {
                _control.Started(sender, total, Now());
                _active = _control.Active;
            }
            Activity();
        }
        catch (Exception e) { _log.Once("a transfer's start", e); }
    }

    private nint Destroy(nint sender, uint flags)
    {
        if (sender != 0) lock (_gate)
        {
            _control.Destroyed(sender);
            _active = _control.Active;
        }
        return _dtor!.OriginalFunction(sender, flags);
    }

    private byte Packet(nint self, nint peer, nint data, int length, byte channel)
    {
        var ok = _packet!.OriginalFunction(self, peer, data, length, channel);
        if (ok == 0) _backpressure = true;
        if (Volatile.Read(ref _active) > 0) Activity();
        return ok;
    }
}
