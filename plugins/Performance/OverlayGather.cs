using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The gather of the overlay widgets: of the 2D objects the graphics keeps, from the last to the first, each
/// object's widget whose flags say it is one goes into the output, as the game's own gather does. While it goes,
/// the objects four and two places ahead, and the widget of the second one, are read into the cache, so the
/// loop does not wait for them one at a time.
/// </summary>
internal sealed unsafe class OverlayGather
{
    [Function(CallingConventions.Microsoft)] internal delegate int GatherFn(nint self, nint output);

    private const int ObjectsAt = 0x68, CountAt = 0x74, WidgetAt = 0x148, Flags1 = 0x74, Flags2 = 0x75;
    private IHook<GatherFn>? _gather;

    internal void Install(Logger log) =>
        Part.Try(log, "the overlay widgets' gather", () => _gather = Patches.Hook<GatherFn>(Sig.Find(Signatures.OverlayGather), (self, output) => Gather((byte*)self, (void**)output)));

    /// <summary>Puts the overlay widgets of the graphics' objects into <paramref name="output"/>, last first: how many.</summary>
    internal static int Gather(byte* self, void** output)
    {
        var last = *(int*)(self + CountAt) - 1;
        if (last < 0) return 0;
        var objects = *(byte***)(self + ObjectsAt);
        var found = 0;
        for (var i = last; i >= 0; i--)
        {
            if (i >= 4) Sse.Prefetch0(objects[i - 4] + WidgetAt);
            if (i >= 2)
            {
                var ahead = *(byte**)(objects[i - 2] + WidgetAt);
                if (ahead != null) Sse.Prefetch0(ahead);
            }
            var widget = *(byte**)(objects[i] + WidgetAt);
            if (widget == null) continue;
            var flags = widget[Flags2];
            if ((flags & 8) == 0 || (widget[Flags1] & 4) == 0 || (flags & 4) != 0) continue;
            output[found++] = widget;
        }
        return found;
    }
}
