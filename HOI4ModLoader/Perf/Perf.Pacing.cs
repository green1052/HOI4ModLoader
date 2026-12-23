using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HOI4ModLoader;

internal static unsafe partial class Perf
{
    /// <summary>
    /// Speed 5 frame pacing (several game hours in one drawn frame), alert throttling and the navy's daily update running
    /// beside the air's, with the hourly and daily tick hooks whose counting they share.
    /// </summary>
    internal static unsafe partial class Pacing
    {
        private const uint InputQueues = 0x0001 | 0x0004; // QS_KEY | QS_MOUSEBUTTON

        /// <summary>The frame as the game state shows it; the defaults mean "do not batch". Speed 4 is speed 5.</summary>
        internal record struct Frame(int Players, int Speed, bool Paused, bool ModalBlocked, bool InputPending, bool TickAdvanced, bool Daily);

        [Function(CallingConventions.Microsoft)] private delegate void TickFn(nint self);
        [Function(CallingConventions.Microsoft)] private delegate ulong IdlerIdleFn(nint idler, byte flag);
        [Function(CallingConventions.Microsoft)] private delegate void SpeedTimerFn(nint gamestate, float dt);
        [Function(CallingConventions.Microsoft)] private delegate void TickCommandFn(nint cmd);
        [Function(CallingConventions.Microsoft)] private delegate void AlertUpdateFn(nint alerts);
        [Function(CallingConventions.Microsoft)] private delegate void NavyDailyFn(nint navy);
        [Function(CallingConventions.Microsoft)] private delegate void AirDailyFn(nint air, nint arg2);

        private static PerfFeature _bits;
        private static IHook<TickFn>? _hourly; // the hourly tick hook: while it is enabled, the tick hooks are in
        [ThreadStatic] private static bool _inBatch;

        // The navy's daily update runs on a helper thread: it waits for _posted, and _done says it has finished.
        private static Thread? _helper;
        private static readonly ManualResetEventSlim _posted = new(false), _done = new(false);
        private static nint _navyOriginal, _argument;

        internal static PerfFeature Install(ref PerfState state)
        {
            _bits = 0; // this install's bits only: the tests install again and again
            var frame = (state.Speed5Pacing || state.AlertIntervalMs > 0)
                && state.gamestate_speed_offset != 0 && state.gamestate_num_players_offset != 0 && state.idler_paused_offset != 0 && state.idler_modal_offset != 0;
            if (frame && !SelfTest())
            {
                Log.Info("perf: the frame pacing failed its self-test, off");
                frame = false;
            }
            if (frame)
            {
                // What the frame shows is read from the game state and idler the last frame touched.
                IHook<IdlerIdleFn>? idler = null;
                IHook<SpeedTimerFn>? timer = null;
                idler = Patches.Hook<IdlerIdleFn>(state.idler_idle, (self, flag) =>
                {
                    State.Idler = self;
                    State.IdlerSeen = Now();
                    return idler!.OriginalFunction(self, flag);
                });
                timer = Patches.Hook<SpeedTimerFn>(state.speed_timer, (self, dt) =>
                {
                    See(self);
                    timer!.OriginalFunction(self, dt);
                });
                if (state.Speed5Pacing && state.MaxTicksPerFrame > 1)
                {
                    IHook<TickCommandFn>? tick = null;
                    tick = Patches.Hook<TickCommandFn>(state.tick_execute, cmd => Execute(tick!, cmd));
                    _bits |= PerfFeature.Pacing;
                }
                if (state.AlertIntervalMs > 0)
                {
                    IHook<AlertUpdateFn>? alert = null;
                    alert = Patches.Hook<AlertUpdateFn>(state.alert_update, self => AlertUpdate(alert!, self));
                    _bits |= PerfFeature.Alerts;
                }
            }
            if (state.DailyConcurrency && state.gamestate_navy_offset != 0 && StartHelper())
            {
                // Navy first: without its hook the navy's daily update would run twice, beside the air's and again after.
                IHook<NavyDailyFn>? navy = null;
                IHook<AirDailyFn>? air = null;
                navy = Patches.Hook<NavyDailyFn>(state.navy_daily, self => NavyDaily(navy!, self));
                _navyOriginal = navy.OriginalFunctionAddress;
                air = Patches.Hook<AirDailyFn>(state.air_daily, (self, arg2) => AirDaily(air!, self, arg2));
                _bits |= PerfFeature.Dag;
            }
            if (_bits != 0)
                Log.Info($"perf: speed 5 pacing {On(_bits & PerfFeature.Pacing)}, alerts every {((_bits & PerfFeature.Alerts) != 0 ? state.AlertIntervalMs : 0)} ms, daily DAG {On(_bits & PerfFeature.Dag)}");
            InstallTicks(ref state);
            return _bits;

            static string On(PerfFeature bits) => bits != 0 ? "on" : "off";
        }

        /// <summary>
        /// The hourly and daily update hooks, for the features that count ticks: the spin wait, the main thread's pin, speed 5
        /// pacing, the daily DAG or the start-up file cache, which the first hour detaches. Both or neither, and once while
        /// they are on: <see cref="Vfs.Install(string, ref PerfState)"/> calls it again once the cache is.
        /// </summary>
        internal static void InstallTicks(ref PerfState state)
        {
            if (_hourly is { IsHookEnabled: true } || !(Threads.Spinning || Threads.PinsMain || (_bits & (PerfFeature.Pacing | PerfFeature.Dag)) != 0 || Vfs.Active)) return;
            IHook<TickFn>? hourly = null, daily = null;
            daily = Patches.Hook<TickFn>(state.daily_update, self => Daily(daily!, self));
            hourly = Patches.Hook<TickFn>(state.hourly_update, self => Hourly(hourly!, self));
            _hourly = hourly;
        }

        // ---- the frame ----

        /// <summary>
        /// Another tick fits this frame only while single player, at speed 5, running, with no input waiting and an hour
        /// having passed in the last one, and inside the time budget: <paramref name="ticksDone"/> ticks so far,
        /// <paramref name="elapsedMs"/> of the budget spent, <paramref name="estimateMs"/> expected for one more.
        /// </summary>
        internal static bool NextTickFits(ref PerfState state, in Frame frame, int ticksDone, double elapsedMs, double estimateMs)
        {
            if (ticksDone >= state.MaxTicksPerFrame || !frame.TickAdvanced) return false;
            if (frame.Players > 1 || frame.Speed != 4) return false;
            if (frame.Paused || frame.ModalBlocked || frame.InputPending) return false;
            if (state.StopOnDaily && frame.Daily) return false;
            if (estimateMs < 0.5) estimateMs = 0.5;
            return elapsedMs + estimateMs <= state.FrameBudgetMs;
        }

        /// <summary>
        /// The alerts may wait only in the frame state speed 5 pacing batches in, and only while their last run is
        /// younger than <paramref name="interval"/>; a <paramref name="last"/> of 0 means they never ran.
        /// </summary>
        internal static bool AlertsCanWait(in Frame frame, long now, long last, long interval)
        {
            if (interval <= 0) return false;
            if (frame.Players > 1 || frame.Speed != 4 || frame.Paused || frame.ModalBlocked || frame.InputPending) return false;
            if (last == 0) return false;
            return now - last < interval;
        }

        /// <summary>
        /// The frame as the game state shows it, at QPC time <paramref name="now"/>. False while it cannot be known: an
        /// offset missing, or the game state and the idler not seen for two seconds. Then it says one player, paused.
        /// </summary>
        internal static bool TrySample(long now, out Frame frame)
        {
            frame = new Frame(1, 0, true, false, false, false, false);
            ref var s = ref State;
            if (s.gamestate_speed_offset == 0 || s.gamestate_num_players_offset == 0 || s.idler_paused_offset == 0 || s.idler_modal_offset == 0) return false;
            var gamestate = s.Gamestate;
            var idler = s.Idler;
            var gamestateSeen = s.GamestateSeen;
            var idlerSeen = s.IdlerSeen;
            if (gamestate == 0 || idler == 0) return false;
            if (now - gamestateSeen > s.QpcFrequency * 2 || now - idlerSeen > s.QpcFrequency * 2) return false;
            frame = new Frame(
                Volatile.Read(ref *(int*)(gamestate + s.gamestate_num_players_offset)),
                Volatile.Read(ref *(int*)(gamestate + s.gamestate_speed_offset)),
                Volatile.Read(ref *(byte*)(idler + s.idler_paused_offset)) != 0,
                Volatile.Read(ref *(byte*)(idler + s.idler_modal_offset)) != 0,
                (GetQueueStatus(InputQueues) & InputQueues) != 0,
                false, false);
            return true;
        }

        /// <summary>How long an hourly tick takes, blended: the first length, then an eighth of the newest each time.</summary>
        internal static ulong Blend(ulong average, ulong length) => average == 0 ? length : (average * 7 + length) >> 3;

        private static double HourlyMs => State.QpcFrequency != 0 ? (double)State.HourlyEma * 1000.0 / State.QpcFrequency : 0.0;

        /// <summary>The self-test: the decisions above on known answers. A false result keeps them from installing.</summary>
        internal static bool SelfTest()
        {
            var state = new PerfState { MaxTicksPerFrame = 6, StopOnDaily = true, FrameBudgetMs = 42 };
            var frame = new Frame(1, 4, false, false, false, true, false);
            var ok = NextTickFits(ref state, in frame, 1, 1, 1);
            ok &= !NextTickFits(ref state, in frame, 6, 1, 1); // the tick limit
            ok &= !NextTickFits(ref state, frame with { TickAdvanced = false }, 1, 1, 1); // no hour passed
            ok &= !NextTickFits(ref state, frame with { Players = 2 }, 1, 1, 1); // multiplayer
            ok &= !NextTickFits(ref state, frame with { Speed = 3 }, 1, 1, 1); // a slower speed
            ok &= !NextTickFits(ref state, frame with { Paused = true }, 1, 1, 1);
            ok &= !NextTickFits(ref state, frame with { ModalBlocked = true }, 1, 1, 1);
            ok &= !NextTickFits(ref state, frame with { InputPending = true }, 1, 1, 1);
            ok &= !NextTickFits(ref state, frame with { Daily = true }, 1, 1, 1); // the day boundary
            ok &= !NextTickFits(ref state, in frame, 1, 42, 1); // the budget is spent
            ok &= AlertsCanWait(in frame, 1000, 900, 200);
            ok &= !AlertsCanWait(in frame, 1000, 0, 200); // never ran yet
            ok &= !AlertsCanWait(in frame, 1100, 900, 200); // the interval is over
            ok &= !AlertsCanWait(frame with { Paused = true }, 1000, 900, 200);
            ok &= !AlertsCanWait(in frame, 1000, 900, 0); // no throttling asked for
            return ok;
        }

        // ---- the hooks ----

        private static void See(nint gamestate)
        {
            State.Gamestate = gamestate;
            State.GamestateSeen = Now();
        }

        private static void Hourly(IHook<TickFn> hook, nint gamestate)
        {
            var started = Now();
            Vfs.Detach(); // by its first hour the game has read what it needs
            Threads.PinMain();
            See(gamestate);
            hook.OriginalFunction(gamestate);
            try // guarded here: the hook's own guard would run the original again, a second game hour
            {
                var ended = Now();
                Volatile.Write(ref State.LastTickQpc, ended);
                State.HourlySeq++;
                if (ended > started) State.HourlyEma = Blend(State.HourlyEma, (ulong)(ended - started));
            }
            catch (Exception e) { Log.Once("hourly tick bookkeeping", e); }
        }

        private static void Daily(IHook<TickFn> hook, nint gamestate)
        {
            State.DailyGamestate = gamestate;
            State.NavyDagDone = 0;
            State.InDaily = gamestate != 0 && !Multiplayer; // multiplayer: one daily update after the other, as vanilla
            hook.OriginalFunction(gamestate);
            try // guarded here: the hook's own guard would run the original again, a second day
            {
                State.InDaily = false;
                State.NavyDagDone = 0;
                State.DailyGamestate = 0;
                Volatile.Write(ref State.LastTickQpc, Now());
                State.DailySeq++;
            }
            catch (Exception e) { Log.Once("daily tick bookkeeping", e); }
        }

        // One game hour, and while they fit the frame (see NextTickFits) the next ones in the same frame.
        private static void Execute(IHook<TickCommandFn> hook, nint cmd)
        {
            if (_inBatch || !State.Speed5Pacing || State.MaxTicksPerFrame <= 1)
            {
                hook.OriginalFunction(cmd);
                return;
            }
            _inBatch = true;
            try
            {
                var start = Now();
                var msPerTick = 1000.0 / State.QpcFrequency;
                for (var ticks = 1; ; ticks++)
                {
                    var hours = State.HourlySeq;
                    var days = State.DailySeq;
                    hook.OriginalFunction(cmd);
                    try // guarded here: the hook's own guard would run the original again, a second game hour
                    {
                        var now = Now();
                        if (!TrySample(now, out var frame)) break;
                        frame = frame with { TickAdvanced = State.HourlySeq > hours, Daily = State.DailySeq > days };
                        if (!NextTickFits(ref State, in frame, ticks, (now - start) * msPerTick, HourlyMs)) break;
                    }
                    catch (Exception e) { Log.Once("speed 5 pacing", e); break; }
                }
            }
            finally { _inBatch = false; }
        }

        // Alerts wait only in the frame state speed 5 pacing batches in, and only while the last run is younger than the interval.
        private static void AlertUpdate(IHook<AlertUpdateFn> hook, nint alerts)
        {
            var interval = State.QpcFrequency * State.AlertIntervalMs / 1000;
            if (interval > 0)
            {
                var now = Now();
                if (TrySample(now, out var frame) && AlertsCanWait(in frame, now, State.LastAlertQpc, interval)) return;
                State.LastAlertQpc = now;
            }
            hook.OriginalFunction(alerts);
        }

        // The daily update: the game state whose navy runs beside the air update.
        private static void NavyDaily(IHook<NavyDailyFn> hook, nint navy)
        {
            if (State.InDaily && State.NavyDagDone != 0 && State.NavyDagDone == navy)
            {
                State.NavyDagDone = 0; // the helper ran it beside the air update
                return;
            }
            hook.OriginalFunction(navy);
        }

        private static void AirDaily(IHook<AirDailyFn> air, nint wing, nint arg2)
        {
            var navy = State.InDaily && State.DailyGamestate != 0 ? *(nint*)(State.DailyGamestate + State.gamestate_navy_offset) : 0;
            if (navy == 0)
            {
                air.OriginalFunction(wing, arg2);
                return;
            }
            _done.Reset();
            _argument = navy;
            _posted.Set(); // the helper runs the navy's daily update...
            air.OriginalFunction(wing, arg2); // ...beside the air's
            _done.Wait();
            _done.Reset();
            State.NavyDagDone = navy;
        }

        /// <summary>One helper thread for the navy half of the daily update: started once, it never ends.</summary>
        private static bool StartHelper()
        {
            if (_helper != null) return true;
            var helper = new Thread(() =>
            {
                for (;;)
                {
                    _posted.Wait();
                    _posted.Reset();
                    try { ((delegate* unmanaged<nint, void>)_navyOriginal)(_argument); }
                    catch (Exception e) { Log.Once("perf: the navy's daily update (helper thread)", e); }
                    finally { _done.Set(); } // whatever happened: the main thread must not wait for ever
                }
            }) { IsBackground = true, Name = "HOI4ModLoader perf" };
            helper.Start();
            _helper = helper;
            return true;
        }

        [LibraryImport("user32.dll")]
        private static partial uint GetQueueStatus(uint flags);
    }
}
