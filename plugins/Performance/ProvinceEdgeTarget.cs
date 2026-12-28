using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A province's edge target (the province, an edge's index) is the province id the edge names (the province's +0xB8
/// object's array at +0x70, 48 bytes an edge, the id at +8), turned into a province through the game state's first
/// virtual call (the game state at +8). The game's function is all debug checks around those two reads; here they are
/// made directly.
/// </summary>
internal sealed unsafe class ProvinceEdgeTarget
{
    [Function(CallingConventions.Microsoft)] internal delegate nint TargetFn(nint province, int index);

    private const int Sub = 0xB8, Edges = 0x70, Edge = 48, Id = 8;
    private static JitLayout _game = null!;
    private IHook<TargetFn>? _target;

    internal void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the provinces' edges", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the province edge's target", () =>
            _target = Patches.Hook<TargetFn>(Sig.Find(Signatures.ProvinceEdgeTarget), (province, index) => Target((byte*)province, index, *(nint*)_game.GameState + 8)));
    }

    /// <summary>The province the <paramref name="index"/>'th edge of <paramref name="province"/> leads to, through the game state's first virtual call.</summary>
    internal static nint Target(byte* province, int index, nint gameState)
    {
        var sub = *(byte**)(province + Sub);
        var edges = *(byte**)(sub + Edges);
        var id = *(int*)(edges + (long)index * Edge + Id);
        return ((delegate* unmanaged<nint, int, nint>)(*(nint**)gameState)[0])(gameState, id);
    }
}
