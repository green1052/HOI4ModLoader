using System.Reflection;

namespace Signatures.Tests;

/// <summary>The installed game's folder: the HOI4Dir the project was built with (Directory.Build.props).</summary>
internal static class InstalledGame
{
    public static readonly string Dir = typeof(InstalledGame).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "HOI4Dir").Value!;
}
