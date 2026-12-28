using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using HOI4ModLoader;

namespace Performance;

/// <summary>
/// The day-by-day benchmark. Every hourly tick is timed from the clock readings the task threads' hook of the tick
/// hands on; a line goes to bench_days.csv for every 24 ticks, and bench_summary.txt is written when the game leaves
/// (or the plugin is loaded again). With a number of hours set, the game leaves by itself once that many hours were
/// ticked, the summary written first.
/// </summary>
internal sealed unsafe class Bench
{
    internal const string DaysFile = "bench_days.csv", SummaryFile = "bench_summary.txt";
    private const int HoursPerDay = 24, MostSamples = 20000;

    private static Bench? _live;
    private static bool _listening;
    private static readonly Lock Gate = new();

    private readonly string? _daysFile;
    private readonly string _dir;
    private readonly string _product;
    private readonly long _began;
    private readonly int _exitAfterHours;

    private bool _begun;
    private double _first, _last, _dayBegan;
    private long _hours, _days;
    private int _dayHours;
    private double _work, _maxHour, _dayWork;
    private readonly List<double> _dayWalls = [], _dayWorks = [];

    /// <summary>The run's records go to <paramref name="dir"/>; a new days file starts when <paramref name="logDays"/>, none when the folder cannot be written.</summary>
    internal Bench(string product, string dir, bool logDays, int exitAfterHours)
    {
        _product = product;
        _dir = dir;
        _exitAfterHours = exitAfterHours;
        _began = Stopwatch.GetTimestamp();
        if (!logDays) return;
        try
        {
            _daysFile = Path.Combine(dir, DaysFile);
            File.Delete(_daysFile);
            File.WriteAllText(_daysFile, "day,wall_ms,hourly_work_ms\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _daysFile = null; }
    }

    /// <summary>Listens to the hourly ticks after the parts that already do, and writes the summary when the game leaves.</summary>
    internal void Install()
    {
        lock (Gate)
        {
            _live?.Write("hoi4.exe"); // the plugin loaded again: the run before is summed up first
            _live = this;
        }
        if (!_listening)
        {
            _listening = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { lock (Gate) _live?.Write("hoi4.exe"); };
        }
        var ticked = TaskThreads.HourlyTicked;
        TaskThreads.HourlyTicked = (started, ended) =>
        {
            ticked?.Invoke(started, ended);
            lock (Gate)
                if (Ticked(started, ended))
                {
                    Write("auto_exit_hours reached");
                    Kernel.ExitProcess(0);
                }
        };
    }

    /// <summary>
    /// One tick, with the performance counter's readings at its start and at its end: whether the hours set are reached.
    /// A day's wall time runs from its first tick's start to its last tick's end, and is the ticks' work alone when
    /// the clock went back.
    /// </summary>
    internal bool Ticked(long started, long ended)
    {
        var t0 = Milliseconds(started);
        var t1 = Milliseconds(ended);
        if (!_begun)
        {
            _begun = true;
            _first = t0;
            _dayBegan = t0;
        }
        var work = Math.Max(t1 - t0, 0);
        _last = t1;
        var hours = ++_hours;
        _work += work;
        if (work > _maxHour) _maxHour = work;
        _dayWork += work;
        if (++_dayHours >= HoursPerDay)
        {
            _days++;
            var wall = t1 > _dayBegan ? t1 - _dayBegan : _dayWork;
            if (_dayWalls.Count < MostSamples)
            {
                _dayWalls.Add(wall);
                _dayWorks.Add(_dayWork);
            }
            if (_daysFile != null)
            {
                try { File.AppendAllText(_daysFile, DayLine(_days, wall, _dayWork)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            _dayHours = 0;
            _dayWork = 0;
            _dayBegan = t1;
        }
        return _exitAfterHours > 0 && hours >= _exitAfterHours;
    }

    /// <summary>A day's line: its number, its wall time and the work of its 24 ticks, in milliseconds.</summary>
    internal static string DayLine(long day, double wall, double work) => FormattableString.Invariant($"{day},{wall:F3},{work:F3}\n");

    /// <summary>The value <paramref name="p"/> of the way through the sorted <paramref name="values"/> (0 when there are none).</summary>
    internal static double Percentile(List<double> values, double p)
    {
        if (values.Count == 0) return 0;
        var sorted = values.Order().ToList();
        var index = (int)(p * (sorted.Count - 1));
        return sorted[Math.Min(index, sorted.Count - 1)];
    }

    /// <summary>The summary of the run so far: the executable, the machine, the start-up, the hours and the days.</summary>
    internal string Summary(string subject)
    {
        var began = Milliseconds(_began);
        var startup = _begun && _first > began ? (_first - began) / 1000.0 : 0.0;
        var wall = _last > _first ? (_last - _first) / 1000.0 : 0.0;
        var pe = Pe();
        var text = $"=== {_product} Summary ===\nPE        : {subject} (ts=0x{pe.Timestamp:X8} img=0x{pe.SizeOfImage:X})\nTopology  : {Topology()}\n";
        text += Inv($"Startup   : {startup:F2}s (plugin start -> first HourlyTick)\n");
        text += Inv($"Sim Hours : {_hours} hours ({_days} days) in {wall:F2}s wall ({(wall > 0.01 ? _days / wall : 0.0):F2} days/sec, {(_hours > 0 ? _work / _hours : 0.0):F2} ms/hr work, max={_maxHour:F2} ms)\n");
        if (_dayWalls.Count > 0)
            text += Inv($"Day Wall  : p50={Percentile(_dayWalls, 0.50):F2}ms | p95={Percentile(_dayWalls, 0.95):F2}ms | work_p50={Percentile(_dayWorks, 0.50):F2}ms | work_p95={Percentile(_dayWorks, 0.95):F2}ms\n");
        return text.Replace("\n", "\r\n");
    }

    private static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    // The gate is held: the tick's thread and the one the process exit runs on both come here.
    private void Write(string subject)
    {
        try { File.WriteAllText(Path.Combine(_dir, SummaryFile), Summary(subject)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static double Milliseconds(long counter) => counter * 1000.0 / Stopwatch.Frequency;

    /// <summary>hoi4.exe's link time and the size of its image, as its header has them.</summary>
    private static (uint Timestamp, int SizeOfImage) Pe()
    {
        var image = NativeLibrary.GetMainProgramHandle();
        var headers = image + *(int*)(image + 0x3C);
        return (*(uint*)(headers + 8), *(int*)(headers + 24 + 56)); // IMAGE_FILE_HEADER.TimeDateStamp, IMAGE_OPTIONAL_HEADER64.SizeOfImage
    }

    private static string Topology()
    {
        var cpu = Cpu.Info;
        return $"{cpu.LogicalCpus} logical CPUs, {cpu.FastCores} fast and {cpu.SlowCores} slow cores{(cpu.Hybrid ? " (hybrid)" : "")}{(cpu.AsymmetricL3 ? " (asymmetric L3)" : "")}, {cpu.CacheDomains} cache domains";
    }
}
