using HOI4ModLoader;
using Reloaded.Hooks.Definitions;

namespace Performance;

/// <summary>
/// What the map draws each frame, with less work: its frustum culling tests four camera planes at a time, and the sort
/// of what is to be drawn is a radix sort, in four parts at once for long lists. Both give the game back what its own
/// code would.
/// </summary>
internal static unsafe partial class MapRender
{
    private static IHook<CullFn>? _cull;
    private static IHook<SortFn>? _sort;

    /// <summary>Installs each on its own: one that fails is logged and off, the other stays on.</summary>
    internal static void Install(Logger log, bool frustumCullSimd, bool parallelRenderSort)
    {
        if (frustumCullSimd) Part.Try(log, "the frustum culling", () => _cull = Patches.Hook<CullFn>(Sig.Find(Signatures.FrustumCull), Cull));
        if (parallelRenderSort) Part.Try(log, "the render keys' sort", () => _sort = Patches.Hook<SortFn>(Sig.Find(Signatures.SortRenderKeys), Sort));
    }
}
