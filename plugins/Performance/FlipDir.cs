using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The direction across a border, turned around: 2 and 0 are each other's and 1 stays. The game answers the same,
/// but anything else first goes through a debug break with a message; here it is 1 at once.
/// </summary>
internal sealed unsafe class FlipDir
{
    [Function(CallingConventions.Microsoft)] internal delegate int FlipFn(int direction);

    private IHook<FlipFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the direction flip", () => _hook = Patches.Hook<FlipFn>(Sig.Find(Signatures.FlipDir), Flip));

    /// <summary>2 and 0 are each other's, 1 stays, and anything else is 1.</summary>
    internal static int Flip(int direction) => direction == 2 ? 0 : direction == 0 ? 2 : 1;
}
