using System.Runtime.Intrinsics.X86;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Draws fewer frames where nobody looks at them: at speed 5 while the simulation runs, in the background, and in
/// the main menu when vertical sync is off. Vertical sync comes off while loading and at speed 5. The simulation is
/// never touched: the map and its animations get their time back on the next drawn frame.
/// </summary>
internal sealed unsafe class Frames
{
    internal readonly record struct Settings(bool Speed5Decouple, int Speed5RenderMs, int IdleGraceMs, int BackgroundRenderMs, bool StartupNoVsync, int MenuFpsCap);

    [Function(CallingConventions.Microsoft)] internal delegate void RenderFn(nint idler);
    [Function(CallingConventions.Microsoft)] internal delegate byte PresentFn(nint device);
    [Function(CallingConventions.Microsoft)] internal delegate void WindowsUpdateFn(nint manager);
    [Function(CallingConventions.Microsoft)] internal delegate void MapUpdateFn(nint map, nint camera, float elapsed, nint idler, byte flag);
    [Function(CallingConventions.Microsoft)] internal delegate void AnimationUpdateFn(nint map, float elapsed);

    private const double WindowsMaxStaleMs = 100, MenuRenderWithinMs = 500, SimActiveWindowMs = 900;
    private const double CaughtUpTime = 0.1; // seconds a skipped update may owe the next drawn frame

    private Settings _settings;
    private readonly Governor _governor = new();
    private IHook<RenderFn>? _render, _frontEnd;
    private IHook<WindowsUpdateFn>? _windows;
    private IHook<MapUpdateFn>? _map;
    private IHook<AnimationUpdateFn>? _animation;
    private IHook<PresentFn>? _present;
    private int _vsyncOffset, _menuFpsCap;

    private bool _seenFirstTick, _speed5Active;
    private long _lastFrontEndRenderBits;
    private ulong _lastTransferTick;
    private double _previousTickStartMs, _previousTickEndMs, _periodEmaMs = 300, _lastMenuPresentMs;
    private int _fastStreak;

    // What this frame decided, shared by the hooks that follow one another in a frame (main thread only).
    private bool _skipRender, _skipWasBackground, _windowsDecisionValid, _windowsSkip, _windowsSkipWasBackground;
    private double _windowsDecisionMs, _lastWindowsUpdateMs;
    private float _mapTime, _animationTime;

    /// <summary>Installs each hook on its own; what fails is logged and off.</summary>
    internal void Install(Settings settings, Logger log)
    {
        _settings = settings;
        var cap = settings.MenuFpsCap;
        if (cap > 0 && cap < 15) cap = 15;
        else if (cap > 1000) cap = 1000;
        _menuFpsCap = cap;
        var grace = Math.Max(settings.IdleGraceMs, 0);
        _governor.Init(new Governor.Policy(settings.Speed5Decouple, settings.Speed5RenderMs, (uint)grace, settings.BackgroundRenderMs));
        void onTick(long started, long ended) => Tick(_governor.Milliseconds(started), _governor.Milliseconds(ended));
        TaskThreads.HourlyTicked = onTick; // replaces the previous frame module's: only the live one is told
        if (settings.Speed5RenderMs > 16)
        {
            var target = (uint)(settings.Speed5RenderMs + 0.5);
            _governor.SetControllerBounds(target, target, 20, (ulong)grace * 1000);
        }
        if (!settings.Speed5Decouple && settings.BackgroundRenderMs <= 0 && !settings.StartupNoVsync && cap == 0)
        {
            log.Info("frames: nothing to do with these settings");
            return;
        }
        Part.Try(log, "skipping frames in play", () => _render = Patches.Hook<RenderFn>(Sig.Find(Signatures.InGameRender), RenderInGame));
        Part.Try(log, "the scripted windows' update", () => _windows = Patches.Hook<WindowsUpdateFn>(Sig.Find(Signatures.ScriptedWindowsUpdate), UpdateWindows));
        Part.Try(log, "the map's update", () => _map = Patches.Hook<MapUpdateFn>(Sig.Find(Signatures.MapUpdate), UpdateMap));
        Part.Try(log, "the map's animations", () => _animation = Patches.Hook<AnimationUpdateFn>(Sig.Find(Signatures.MapAnimation), UpdateAnimation));
        if (settings.StartupNoVsync || cap > 0)
            Part.Try(log, "the main menu's render", () => _frontEnd = Patches.Hook<RenderFn>(Sig.Find(Signatures.FrontEndRender), RenderFrontEnd));
        if (settings.StartupNoVsync || settings.Speed5Decouple || cap > 0)
            Part.Try(log, "vertical sync", () =>
            {
                var present = Sig.Find(Signatures.Present);
                _vsyncOffset = VsyncOffset(new ReadOnlySpan<byte>((void*)present, 0x260));
                if (_vsyncOffset == 0) throw new InvalidOperationException("CD3D11Device::Present does not show its vertical sync flag");
                _present = Patches.Hook<PresentFn>(present, Present);
            });
    }

    /// <summary>
    /// The device's vertical sync flag: the byte Present compares with 0 shortly before it calls the swap chain's
    /// Present (slot 0x40). 0 when the code is not shaped like that.
    /// </summary>
    internal static int VsyncOffset(ReadOnlySpan<byte> present)
    {
        for (var i = 0; i + 4 <= Math.Min(present.Length, 0x260); i++)
        {
            if (present[i] != 0x41 || present[i + 1] != 0xFF || present[i + 2] != 0x51 || present[i + 3] != 0x40) continue;
            for (var j = i - 4; j >= Math.Max(0, i - 0x90); j--)
                if (present[j] == 0x80 && present[j + 1] == 0x7B && present[j + 3] == 0) return present[j + 2];
            break;
        }
        return 0;
    }

    /// <summary>A multiplayer transfer is running: for three seconds no frame is dropped and vertical sync stays as it is.</summary>
    internal void TransferActive() => Volatile.Write(ref _lastTransferTick, Kernel.GetTickCount64());

    /// <summary>Told of every frame drawn in play and of every hourly tick: the compiled triggers watch the game world with it.</summary>
    internal Action? Watched { get; set; }

    /// <summary>Whether a multiplayer transfer ran in the last three seconds.</summary>
    internal bool TransferRecentlyActive()
    {
        var last = Volatile.Read(ref _lastTransferTick);
        return last != 0 && Kernel.GetTickCount64() - last <= 3000;
    }

    // ---- the hourly tick: the first one ends the start-up, three fast ones in a row make speed 5 ----

    /// <summary>One hourly tick ran from <paramref name="startMs"/> to <paramref name="endMs"/>.</summary>
    internal void Tick(double startMs, double endMs)
    {
        Watched?.Invoke();
        _seenFirstTick = true;
        _governor.SimActiveAt(endMs);
        if (_previousTickStartMs > 0)
        {
            var periodMs = startMs - _previousTickStartMs;
            var workMs = endMs - startMs;
            var gapMs = startMs - _previousTickEndMs;
            if (periodMs > 0 && periodMs < 2500) _periodEmaMs = _periodEmaMs * 0.75 + periodMs * 0.25;
            // Fast: a short tick period on average, or a tick that fills the frame it is given.
            var fast = _periodEmaMs < 170 || workMs >= 45 && gapMs <= 35;
            _fastStreak = fast ? Math.Min(_fastStreak + 1, 8) : 0;
            _speed5Active = _fastStreak >= 3;
        }
        _previousTickStartMs = startMs;
        _previousTickEndMs = endMs;
    }

    /// <summary>Whether the hourly ticks came fast enough of late for speed 5 to be taken as running.</summary>
    internal bool Speed5Active => _speed5Active;

    /// <summary>
    /// Whether this frame need not be drawn: only once the game ticks, and while it is at speed 5 or in the background.
    /// In the background one frame is drawn per background interval; in front at speed 5, one per render interval
    /// while the player is not at the controls.
    /// </summary>
    private bool SkipVisuals(double nowMs, out bool background)
    {
        background = false;
        if (!_seenFirstTick || TransferRecentlyActive() || !_governor.SimRecentlyActive(nowMs, SimActiveWindowMs)) return false;
        if (!_governor.ProcessForeground(true))
        {
            var lastRender = _governor.LastRenderMs();
            if (lastRender > 0 && nowMs - lastRender < _settings.BackgroundRenderMs) background = true;
            return background;
        }
        if (!_settings.Speed5Decouple || !_speed5Active) return false;
        if (_settings.Speed5RenderMs <= 16) return _governor.SkipForegroundVisuals(nowMs);
        // A longer render interval: the controller's pace, and nothing is dropped while the player is active.
        if (_governor.UserInteractive(nowMs, _settings.IdleGraceMs, true)) return false;
        var last = _governor.LastRenderMs();
        if (last <= 0) return false;
        var target = (uint)(_settings.Speed5RenderMs + 0.5);
        var paced = _governor.AdaptiveIntervalMs(_governor.NowUs(), target, target, 16, (ulong)(uint)_settings.IdleGraceMs * 1000, 500_000, 20);
        return nowMs - last < paced;
    }

    // ---- the hooks, in the order the game calls them in a frame ----

    private void UpdateWindows(nint manager)
    {
        Watched?.Invoke();
        var nowMs = _governor.NowMs();
        var skip = SkipVisuals(nowMs, out var background);
        _windowsDecisionValid = true;
        _windowsDecisionMs = nowMs;
        _windowsSkip = skip;
        _windowsSkipWasBackground = background;
        // The scripted windows (a mod's or the game's own GUI hooks) may be a moment behind, but never longer than 100 ms.
        var fresh = _lastWindowsUpdateMs > 0 && nowMs >= _lastWindowsUpdateMs && nowMs - _lastWindowsUpdateMs < WindowsMaxStaleMs;
        if (skip && fresh) return;
        _windows!.OriginalFunction(manager);
        _lastWindowsUpdateMs = nowMs;
    }

    private void UpdateMap(nint map, nint camera, float elapsed, nint idler, byte flag)
    {
        var nowMs = _governor.NowMs();
        bool background = false, skip;
        if (!_windowsDecisionValid) skip = SkipVisuals(nowMs, out background);
        else
        {
            // The windows' update decided moments ago in this frame: go with it, unless the player has input pending.
            _windowsDecisionValid = false;
            var age = nowMs - _windowsDecisionMs;
            if (age >= 0 && age < 25)
            {
                background = _windowsSkipWasBackground;
                skip = _windowsSkip && (background || !_governor.PendingUserInput());
            }
            else skip = SkipVisuals(nowMs, out background);
        }
        if (skip)
        {
            _mapTime = Math.Min(_mapTime + elapsed, (float)CaughtUpTime);
            _skipRender = true;
            _skipWasBackground = background;
            return;
        }
        _skipRender = false;
        var withOwed = elapsed + _mapTime;
        _mapTime = 0;
        _map!.OriginalFunction(map, camera, withOwed, idler, flag);
    }

    private void UpdateAnimation(nint map, float elapsed)
    {
        if (_map != null && _skipRender)
        {
            _animationTime = Math.Min(_animationTime + elapsed, (float)CaughtUpTime);
            return;
        }
        var withOwed = elapsed + _animationTime;
        _animationTime = 0;
        _animation!.OriginalFunction(map, withOwed);
    }

    private void RenderInGame(nint idler)
    {
        if (_map != null)
        {
            if (!_skipRender) { Draw(idler); return; }
            _skipRender = false; // the map's update was skipped for this frame: the frame is not drawn
            return;
        }
        if (!SkipVisuals(_governor.NowMs(), out _)) Draw(idler);
    }

    private void Draw(nint idler)
    {
        var startedUs = _governor.NowUs();
        _render!.OriginalFunction(idler);
        var endedUs = _governor.NowUs();
        if (endedUs >= startedUs) _governor.FrameRendered(endedUs, endedUs - startedUs);
        _governor.RenderCompletedAt(_governor.NowMs());
    }

    private void RenderFrontEnd(nint idler)
    {
        Volatile.Write(ref _lastFrontEndRenderBits, BitConverter.DoubleToInt64Bits(_governor.NowMs()));
        _frontEnd!.OriginalFunction(idler);
    }

    private byte Present(nint device)
    {
        var nowMs = _governor.NowMs();
        var lastMenuRender = BitConverter.Int64BitsToDouble(Volatile.Read(ref _lastFrontEndRenderBits));
        var inMainMenu = _frontEnd != null && lastMenuRender > 0 && nowMs - lastMenuRender >= 0 && nowMs - lastMenuRender < MenuRenderWithinMs;
        var transfer = TransferRecentlyActive();

        // Without vertical sync while loading, during a transfer, and at speed 5: the device's flag is off for this one call.
        var flag = (byte*)(device + _vsyncOffset);
        var skipVsync = device != 0 && _vsyncOffset != 0 && *flag != 0
            && (transfer
                || _settings.StartupNoVsync && !_seenFirstTick && !inMainMenu
                || (_settings.StartupNoVsync || _settings.Speed5Decouple) && _speed5Active && _governor.SimRecentlyActive(nowMs, SimActiveWindowMs));
        if (skipVsync)
        {
            var was = *flag;
            *flag = 0;
            try { _lastMenuPresentMs = 0; return _present!.OriginalFunction(device); } // the next frame does not continue a menu pacing
            finally { *flag = was; }
        }

        // In the main menu without vertical sync, no more frames per second than the cap.
        if (inMainMenu && !transfer && _menuFpsCap > 0)
        {
            if (*flag == 0) PaceMenu(1000.0 / _menuFpsCap);
            else _lastMenuPresentMs = 0;
        }
        else _lastMenuPresentMs = 0;
        return _present!.OriginalFunction(device);
    }

    private void PaceMenu(double targetMs)
    {
        var nowMs = _governor.NowMs();
        if (_lastMenuPresentMs > 0)
        {
            var elapsed = nowMs - _lastMenuPresentMs;
            if (elapsed >= 0 && elapsed < targetMs)
            {
                // Most of the wait is slept away, the rest is spun: the frame lands on the target, not after it.
                var remaining = targetMs - elapsed;
                if (remaining > 2 && remaining - 1.5 >= 1) Kernel.Sleep((uint)(remaining - 1.5));
                for (;;)
                {
                    nowMs = _governor.NowMs();
                    if (nowMs - _lastMenuPresentMs >= targetMs) break;
                    Sse.Pause();
                }
            }
        }
        _lastMenuPresentMs = nowMs;
    }
}
