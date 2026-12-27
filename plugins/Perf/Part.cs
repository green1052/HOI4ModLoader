using HOI4ModLoader;

namespace Performance;

internal static class Part
{
    /// <summary>Installs one part: when it fails it is off from then on, and one line in the log says why.</summary>
    internal static void Try(Logger log, string what, Action install)
    {
        try { install(); }
        catch (Exception e) { log.Error($"{what}: off: {e.Message}"); }
    }
}
