using HOI4ModLoader;

namespace Signatures.Tests;

public class LoggerTests
{
    /// <summary>A guarded action's first failure is logged with its exception, its repeats once a minute as a count.</summary>
    [Fact]
    public void GuardLogsFirstFailureThenCountsRepeats()
    {
        var what = $"GuardTests {Guid.NewGuid():N}";
        var log = new Logger("GuardTests");
        for (var i = 0; i < 4; i++) log.Guard(what, () => throw new InvalidOperationException("boom"));
        Logger.ReportRepeats();
        Logger.ReportRepeats(); // nothing failed since: not repeated
        // The writer keeps the file open: read with the same sharing.
        using var file = new FileStream(Path.Combine(Loader.ModsDir, "LogOutput.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var text = new StreamReader(file).ReadToEnd();
        var repeated = $"{what}: failed 3 more times since it was last logged";
        Assert.Contains($"{what}: System.InvalidOperationException: boom", text);
        Assert.Equal(2, text.Split(repeated).Length); // once
    }
}
