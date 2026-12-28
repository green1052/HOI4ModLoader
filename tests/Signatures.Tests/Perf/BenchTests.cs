using System.Diagnostics;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The benchmark on paper: 24 ticks make a day of their wall time and their work, the days' file takes a line a day,
/// the percentiles are taken of the sorted days, and the hours set are reached after that many ticks.
/// </summary>
public class BenchTests
{
    [Fact]
    public void TwentyFourTicksMakeADayOfTheirWallTimeAndTheirWork()
    {
        var bench = new Bench("Performance v1", "", false, 0);
        var second = Stopwatch.Frequency;
        // 25 ticks of half a second's work each, a second apart: the first day is 23.5 s of wall and 12 s of work.
        for (var i = 0; i < 25; i++) bench.Ticked(i * second, i * second + second / 2);
        var summary = bench.Summary("hoi4.exe");
        Assert.Contains("=== Performance v1 Summary ===", summary);
        Assert.Contains("PE        : hoi4.exe (ts=0x", summary);
        Assert.Contains("Sim Hours : 25 hours (1 days) in 24.50s wall (0.04 days/sec, 500.00 ms/hr work, max=500.00 ms)", summary);
        Assert.Contains("Day Wall  : p50=23500.00ms | p95=23500.00ms | work_p50=12000.00ms | work_p95=12000.00ms", summary);
    }

    [Fact]
    public void TheHoursSetAreReachedAfterThatManyTicksAndNeverWithout()
    {
        var second = Stopwatch.Frequency;
        var never = new Bench("p", "", false, 0);
        for (var i = 0; i < 100; i++) Assert.False(never.Ticked(i * second, i * second + 1));
        var five = new Bench("p", "", false, 5);
        for (var i = 0; i < 4; i++) Assert.False(five.Ticked(i * second, i * second + 1));
        Assert.True(five.Ticked(4 * second, 4 * second + 1));
    }

    [Fact]
    public void ADaysLineAndThePercentilesAreAsWritten()
    {
        Assert.Equal("7,1234.500,99.250\n", Bench.DayLine(7, 1234.5, 99.25));
        Assert.Equal(0, Bench.Percentile([], 0.5));
        var days = new List<double> { 5, 1, 3, 2, 4 };
        Assert.Equal(1, Bench.Percentile(days, 0));
        Assert.Equal(3, Bench.Percentile(days, 0.5));
        Assert.Equal(4, Bench.Percentile(days, 0.95)); // 95% of the way from the first to the last of five: the fourth
        Assert.Equal(5, Bench.Percentile(days, 1));
    }

    [Fact]
    public void TheDaysFileStartsAFreshOneWithItsHeaderAndTakesALineADay()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hoi4-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, Bench.DaysFile);
            File.WriteAllText(file, "the last run's");
            var bench = new Bench("p", dir, true, 0);
            Assert.Equal("day,wall_ms,hourly_work_ms\n", File.ReadAllText(file));

            var second = Stopwatch.Frequency;
            for (var i = 0; i < 25; i++) bench.Ticked(i * second, i * second + second);
            Assert.Equal("day,wall_ms,hourly_work_ms\n1,24000.000,24000.000\n", File.ReadAllText(file));
        }
        finally { Directory.Delete(dir, true); }
    }
}
