namespace Signatures.Tests;

public class SolutionTests
{
    /// <summary>
    /// The solution builds every plugin, so a release has it: LocFallback was once built only through this test project's
    /// wildcard reference.
    /// </summary>
    [Fact]
    public void ListsEveryPlugin()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "HOI4ModLoader.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var solution = File.ReadAllText(Path.Combine(root.FullName, "HOI4ModLoader.slnx"));
        var projects = Directory.GetFiles(Path.Combine(root.FullName, "plugins"), "*.csproj", SearchOption.AllDirectories);
        Assert.NotEmpty(projects);
        foreach (var project in projects)
            Assert.Contains($"\"{Path.GetRelativePath(root.FullName, project).Replace('\\', '/')}\"", solution);
    }
}
