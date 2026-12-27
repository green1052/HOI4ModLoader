using System.Numerics;
using System.Runtime.InteropServices;

namespace Performance;

/// <summary>
/// What frame decisions are made from: the clock, whether the game is in front, the player's input of the last moments,
/// and how long frames and ticks took. Main thread only.
/// </summary>
internal sealed class Governor
{
    /// <summary>
    /// With <paramref name="Speed5Decouple"/> frames are dropped at speed 5 while the last drawn one is younger than
    /// <paramref name="Speed5RenderMs"/>, in the background one is drawn every <paramref name="BackgroundRenderMs"/>, and
    /// <paramref name="IdleGraceMs"/> is how long the player must have been idle for any to be dropped.
    /// </summary>
    internal readonly record struct Policy(bool Speed5Decouple, double Speed5RenderMs, uint IdleGraceMs, double BackgroundRenderMs);

    private Policy _policy;
    private double _msPerTick;
    private long _frequency;
    private uint _processId;

    // Moments as the bits of their doubles, and durations in microseconds.
    private long _simActiveBits, _renderBits, _interactiveInputBits;
    private long _cameraInputUs = -1; // none so far
    private long _smoothedRenderUs, _renderP95Us, _lastRenderUs = -1, _intervalUs;
    private long _errorQ16, _integralQ16;
    private bool _controllerStarted;
    private uint _minMs = 16, _maxMs, _dutyPercent = 20, _lastIntervalMs;
    private long _holdUs = 250_000;
    private readonly RenderTimes _renderTimes = new();
    private readonly object _gate = new();

    private const long KiQ16 = 13107, KpQ16 = 91750;

    internal void Init(Policy policy)
    {
        var renderMs = policy.Speed5RenderMs;
        _policy = policy with
        {
            Speed5RenderMs = !(renderMs > 0) ? 66 : renderMs < 4 ? 4 : renderMs > 125 ? 125 : renderMs,
            BackgroundRenderMs = policy.BackgroundRenderMs > 0 ? policy.BackgroundRenderMs : 350,
        };
        _ = Kernel.QueryPerformanceFrequency(out _frequency);
        _msPerTick = _frequency > 0 ? 1000.0 / _frequency : 0;
        _processId = (uint)Environment.ProcessId;
        _simActiveBits = _renderBits = _interactiveInputBits = 0;
        _cameraInputUs = -1;
        _smoothedRenderUs = _renderP95Us = _intervalUs = 0;
        _lastRenderUs = -1;
        _errorQ16 = _integralQ16 = 0;
        _controllerStarted = false;
        _minMs = 16;
        _maxMs = (uint)(_policy.Speed5RenderMs + 0.5);
        _dutyPercent = 20;
        _holdUs = 250_000;
        _lastIntervalMs = 0;
        _foregroundPacked = 0;
        _renderTimes.Reset();
    }

    /// <summary>The bounds the adaptive interval is kept in: in milliseconds, for a frame time share of <paramref name="dutyPercent"/>.</summary>
    internal void SetControllerBounds(uint minMs, uint maxMs, uint dutyPercent, ulong holdUs)
    {
        if (maxMs < minMs) maxMs = minMs;
        _minMs = minMs;
        _maxMs = maxMs;
        _dutyPercent = dutyPercent is >= 5 and <= 80 ? dutyPercent : 20;
        _holdUs = (long)holdUs;
    }

    // ---- the clock ----

    /// <summary>Milliseconds since some fixed moment, as a double.</summary>
    internal double NowMs()
    {
        _ = Kernel.QueryPerformanceCounter(out var ticks);
        var msPerTick = _msPerTick;
        if (!(msPerTick > 0))
        {
            var frequency = _frequency;
            if (frequency <= 0) _ = Kernel.QueryPerformanceFrequency(out frequency);
            if (frequency <= 0) return 0;
            msPerTick = 1000.0 / frequency;
        }
        return ticks * msPerTick;
    }

    /// <summary>A counter reading in milliseconds.</summary>
    internal double Milliseconds(long ticks) => ticks * _msPerTick;

    internal ulong NowUs()
    {
        _ = Kernel.QueryPerformanceCounter(out var ticks);
        var frequency = _frequency;
        if (frequency <= 0) _ = Kernel.QueryPerformanceFrequency(out frequency);
        if (frequency <= 0 || ticks <= 0) return 0;
        return (ulong)((ticks / frequency) * 1_000_000 + (ticks % frequency) * 1_000_000 / frequency);
    }

    // ---- what happened when ----

    internal void SimActiveAt(double nowMs) => Volatile.Write(ref _simActiveBits, BitConverter.DoubleToInt64Bits(nowMs));

    internal void RenderCompletedAt(double nowMs) => Volatile.Write(ref _renderBits, BitConverter.DoubleToInt64Bits(nowMs));

    /// <summary>The last drawn frame's moment, 0 before the first.</summary>
    internal double LastRenderMs() => BitConverter.Int64BitsToDouble(Volatile.Read(ref _renderBits));

    internal bool SimRecentlyActive(double nowMs, double windowMs)
    {
        var last = BitConverter.Int64BitsToDouble(Volatile.Read(ref _simActiveBits));
        var since = nowMs - last;
        return last > 0 && since >= 0 && since < windowMs;
    }

    internal void CameraInput(double nowMs) => CameraInputAt(nowMs > 0 ? (ulong)(nowMs * 1000) : NowUs());

    private void CameraInputAt(ulong nowUs)
    {
        var stamped = nowUs == ulong.MaxValue ? nowUs - 1 : nowUs;
        var current = Volatile.Read(ref _cameraInputUs);
        while (current == -1 || (long)stamped > current)
        {
            var previous = Interlocked.CompareExchange(ref _cameraInputUs, (long)stamped, current);
            if (previous == current) break;
            current = previous;
        }
    }

    private bool CameraInteractive(ulong nowUs, ulong holdUs)
    {
        if (holdUs == 0) return false;
        var last = Volatile.Read(ref _cameraInputUs);
        return last != -1 && nowUs >= (ulong)last && nowUs - (ulong)last < holdUs;
    }

    // ---- the player and the window ----

    private const uint QueueKeyOrMouse = 0x0007; // QS_KEY | QS_MOUSE

    /// <summary>Whether a key or mouse message is waiting in the message queue.</summary>
    internal bool PendingUserInput() => (Kernel.GetQueueStatus(QueueKeyOrMouse) >> 16 & QueueKeyOrMouse) != 0;

    /// <summary>Milliseconds since the player last touched keyboard or mouse.</summary>
    internal uint InputIdleMs()
    {
        var info = new Kernel.LastInputInfo { Size = (uint)Marshal.SizeOf<Kernel.LastInputInfo>() };
        return Kernel.GetLastInputInfo(ref info) ? Kernel.GetTickCount() - info.Time : uint.MaxValue;
    }

    /// <summary>Whether a window of this process is in front; <paramref name="fallback"/> when Windows tells nothing.</summary>
    internal bool ProcessForeground(bool fallback)
    {
        var window = Kernel.GetForegroundWindow();
        if (window == 0) return fallback;
        _ = Kernel.GetWindowThreadProcessId(window, out var processId);
        return processId == _processId;
    }

    private long _foregroundPacked; // (the millisecond + 1) << 1 | in front: the last answer, for 100 ms

    /// <summary><see cref="ProcessForeground"/> asked every frame: the answer is kept for 100 ms.</summary>
    private bool ForegroundCached(double nowMs)
    {
        const double cacheMs = 100;
        var now = nowMs > 0 ? (long)nowMs : 0;
        var packed = Volatile.Read(ref _foregroundPacked);
        if (packed != 0)
        {
            var cached = (packed >> 1) - 1;
            if (now >= cached && now - cached < cacheMs) return (packed & 1) != 0;
        }
        var inFront = ProcessForeground(false);
        var stored = now < long.MaxValue - 1 ? now + 1 : long.MaxValue;
        Volatile.Write(ref _foregroundPacked, stored << 1 | (long)(inFront ? 1 : 0));
        return inFront;
    }

    /// <summary>
    /// Whether the player is at the controls: a message is waiting, or input came in the last <paramref name="graceMs"/>
    /// (a moment of input counts for a whole grace period).
    /// </summary>
    internal bool UserInteractive(double nowMs, double graceMs, bool requireForeground)
    {
        if (requireForeground && !ForegroundCached(nowMs)) return false;
        var grace = graceMs > 0 ? (graceMs >= uint.MaxValue ? uint.MaxValue : (uint)graceMs) : 0u;
        if (PendingUserInput() || grace > 0 && InputIdleMs() < grace)
        {
            Volatile.Write(ref _interactiveInputBits, BitConverter.DoubleToInt64Bits(nowMs));
            CameraInput(nowMs);
            return true;
        }
        var lastInput = BitConverter.Int64BitsToDouble(Volatile.Read(ref _interactiveInputBits));
        return lastInput > 0 && graceMs > 0 && nowMs >= lastInput && nowMs - lastInput < graceMs;
    }

    /// <summary>
    /// Whether a frame may be dropped now (the game in front, at speed 5): not while input is pending or the player was
    /// active within the grace period, and only while the last drawn frame is younger than the render interval.
    /// </summary>
    internal bool SkipForegroundVisuals(double nowMs) => SkipForegroundVisuals(nowMs, InputIdleMs(), PendingUserInput());

    internal bool SkipForegroundVisuals(double nowMs, uint idleMs, bool pendingInput)
    {
        if (!_policy.Speed5Decouple || pendingInput) return false;
        if (idleMs < _policy.IdleGraceMs) return false;
        var since = nowMs - LastRenderMs();
        return LastRenderMs() > 0 && since >= 0 && since < _policy.Speed5RenderMs;
    }

    /// <summary>The 95th percentile of the frame times so far, in microseconds; 0 before any.</summary>
    internal ulong RenderP95Us => (ulong)_renderP95Us;

    // ---- how long frames and ticks took ----

    /// <summary>A frame drawn at <paramref name="nowUs"/> took <paramref name="renderUs"/>: feeds the smoothed time, the 95th percentile and the controller.</summary>
    internal void FrameRendered(ulong nowUs, ulong renderUs)
    {
        if (renderUs == 0) return;
        var sample = Math.Min(renderUs, 250_000UL);
        _smoothedRenderUs = _smoothedRenderUs == 0 ? (long)sample : (int)((_smoothedRenderUs * 7 + (long)sample) >> 3);
        var stamped = (long)nowUs;
        var previousStamp = _lastRenderUs;
        _lastRenderUs = stamped;
        lock (_gate)
        {
            _renderTimes.Observe((uint)sample);
            _renderP95Us = (long)_renderTimes.EstimateUs();
            var duty = _dutyPercent is >= 5 and <= 80 ? _dutyPercent : 20u;
            var minMs = _minMs;
            var maxMs = Math.Max(minMs, _maxMs);
            var holdUs = (ulong)_holdUs;
            if (previousStamp == -1 || stamped <= previousStamp) return;
            var frameUs = (ulong)(stamped - previousStamp);
            if (frameUs > 2_000_000 || CameraInteractive((ulong)stamped, holdUs)) return;
            // The interval that would give the frame the target share of its time, steered towards with a controller.
            if (!_controllerStarted)
            {
                _integralQ16 = (long)frameUs << 16;
                _errorQ16 = 0;
                _controllerStarted = true;
            }
            var wantedUs = sample * 100 / duty;
            var error = ((long)wantedUs - (long)frameUs) << 16;
            _errorQ16 = (_errorQ16 * 7 + error) / 8;
            _integralQ16 += KiQ16 * _errorQ16 / 65536;
            var proportional = KpQ16 * _errorQ16 / 65536;
            var raw = _integralQ16 + proportional;
            var least = (long)minMs * 1000 << 16;
            var most = (long)maxMs * 1000 << 16;
            var interval = Math.Clamp(raw, least, most);
            if (interval != raw) _integralQ16 += (interval - raw) / 2;
            var outputUs = (interval + 32768) / 65536;
            _intervalUs = outputUs > 0 ? outputUs : 0;
        }
    }

    // ---- the adaptive interval ----
    //
    // The interval a frame may be dropped for: what the controller arrived at, or else the frame time divided by its
    // target share; at least the time a frame needs while the player is at the camera. After the camera was let go, the
    // interval eases from the interactive one to that with a minimum jerk, and small changes are ignored.

    /// <summary>
    /// A 16.16 fixed point weight that eases from 0 to 1 over <paramref name="rampUs"/> as <paramref name="dtUs"/> grows,
    /// along the smoothest path (minimum jerk): slow at both ends, steepest in the middle.
    /// </summary>
    internal static uint MinJerkQ16(ulong dtUs, ulong rampUs)
    {
        if (rampUs == 0 || dtUs >= rampUs) return 65536;
        if (dtUs == 0) return 0;
        var s = dtUs < 1UL << 48 ? (dtUs << 16) / rampUs : (ulong)(dtUs / (double)rampUs * 65536.0);
        if (s >= 65536) return 65536;
        var s2 = (s * s + 32768) >> 16;
        var s3 = (s2 * s + 32768) >> 16;
        var polynomial = 655360L - 15L * (long)s + 6L * (long)s2;
        var weight = ((long)s3 * polynomial + 32768) >> 16;
        return weight <= 0 ? 0u : weight >= 65536 ? 65536u : (uint)weight;
    }

    /// <summary>
    /// The interval to wait before drawing another frame, in milliseconds between <paramref name="minMs"/> and
    /// <paramref name="maxMs"/>; <paramref name="interactiveMs"/> while the camera is in use.
    /// </summary>
    internal uint AdaptiveIntervalMs(ulong nowUs, uint minMs, uint maxMs, uint interactiveMs = 16, ulong holdUs = 250_000, ulong rampUs = 500_000, uint dutyPercent = 20)
    {
        if (maxMs < minMs) maxMs = minMs;
        if (dutyPercent is < 5 or > 80) dutyPercent = 20;
        var previousDuty = _dutyPercent;
        _dutyPercent = dutyPercent;
        _minMs = minMs;
        _maxMs = maxMs;
        _holdUs = (long)holdUs;

        var p95Ms = _renderP95Us > 0 ? (uint)((_renderP95Us + 999) / 1000) : 0u;
        var interactive = Math.Min(Math.Max(p95Ms, interactiveMs), maxMs);
        if (CameraInteractive(nowUs, holdUs))
        {
            _lastIntervalMs = interactive;
            return interactive;
        }
        uint target = maxMs;
        if (_intervalUs > 0 && previousDuty == dutyPercent) target = (uint)Math.Clamp((_intervalUs + 500) / 1000, minMs, maxMs);
        else if (_smoothedRenderUs > 0) target = (uint)Math.Clamp((_smoothedRenderUs * 100 + dutyPercent * 500) / (dutyPercent * 1000), minMs, maxMs);
        var rawMs = target;
        if (_cameraInputUs != -1 && target > interactive && nowUs >= (ulong)_cameraInputUs + holdUs)
        {
            var weight = MinJerkQ16(nowUs - ((ulong)_cameraInputUs + holdUs), rampUs);
            rawMs = interactive + (uint)(((ulong)(target - interactive) * weight + 32768) >> 16);
        }
        var previous = _lastIntervalMs;
        if (previous != 0 && previous >= minMs && previous <= maxMs && rawMs != interactive)
        {
            var deadband = previous >= 32 ? previous >> 4 : 2u;
            var difference = rawMs > previous ? rawMs - previous : previous - rawMs;
            if (difference <= deadband) return previous;
        }
        _lastIntervalMs = rawMs;
        return rawMs;
    }

    /// <summary>
    /// The 95th percentile of frame times in microseconds, from a histogram that forgets: each sample weighs 16, and
    /// when the weight passes 4096 every bin is halved. The first 32 bins are a microsecond each, then 16 bins per power
    /// of two from 32 µs, the last one for 262 ms and more.
    /// </summary>
    internal sealed class RenderTimes
    {
        private const uint OverflowBin = 240, DecayThreshold = 4096, Unit = 16;
        private readonly ushort[] _bins = new ushort[242];
        private uint _weight, _topBin;

        internal void Reset()
        {
            Array.Clear(_bins);
            _weight = _topBin = 0;
        }

        internal static uint Bin(uint us) => us < 32 ? us : us >= 262144 ? OverflowBin : (uint)(BitOperations.Log2(us) - 3) << 4 | (us >> (int)(BitOperations.Log2(us) - 4) & 15);

        internal static uint BinMidpointUs(uint bin)
        {
            if (bin < 32) return bin;
            var top = Math.Min(bin, OverflowBin);
            var power = (top >> 4) - 1;
            return (16 + (top & 15)) << (int)power | 1u << (int)(power - 1);
        }

        internal void Observe(uint us)
        {
            var bin = Bin(Math.Min(us, 250_000));
            _bins[bin] = (ushort)(_bins[bin] + Unit);
            _weight += Unit;
            if (bin > _topBin) _topBin = bin;
            if (_weight < DecayThreshold) return;
            uint weight = 0, top = 0;
            for (var i = 0; i <= _topBin; i++)
            {
                _bins[i] /= 2;
                if (_bins[i] == 0) continue;
                weight += _bins[i];
                top = (ushort)i;
            }
            _weight = weight;
            _topBin = top;
        }

        /// <summary>The smallest bin whose share with all the slower ones is more than a twentieth of the weight.</summary>
        internal ulong EstimateUs()
        {
            if (_weight == 0) return 0;
            uint tail = 0;
            for (var bin = _topBin; ; bin--)
            {
                tail += _bins[bin];
                if (tail * 20 > _weight) return BinMidpointUs(bin);
                if (bin == 0) return BinMidpointUs(0);
            }
        }
    }
}
