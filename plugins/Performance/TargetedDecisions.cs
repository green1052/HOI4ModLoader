using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The decision manager goes through the targeted decisions again now and then: the ones that may be taken are
/// collected into two lists. Once the first pass has run, a pass with nothing queued for it (the three work
/// counters at 0xF4, 0x19C and 0x1B4 all zero) does no more than clear the two lists' counts at 0x16C and 0x184,
/// so that is all it does here.
/// </summary>
internal sealed unsafe class TargetedDecisions
{
    [Function(CallingConventions.Microsoft)] internal delegate void UpdateFn(nint manager);

    private const int Work1 = 0xF4, Count1 = 0x16C, Count2 = 0x184, Work2 = 0x19C, Work3 = 0x1B4;
    private static bool _primed;
    private IHook<UpdateFn>? _update;

    internal void Install(Logger log)
    {
        Part.Try(log, "the targeted decisions' update", () => _update = Patches.Hook<UpdateFn>(Sig.Find(Signatures.TargetedDecisionsUpdate), Update));
    }

    private void Update(nint manager)
    {
        // The first pass runs as the game has it, so that nothing is skipped before the manager was ever filled.
        if (manager != 0 && Volatile.Read(ref _primed) && Work((byte*)manager) == 0)
        {
            Clear((byte*)manager);
            return;
        }
        _update!.OriginalFunction(manager);
        Volatile.Write(ref _primed, true);
    }

    /// <summary>The work queued for a pass: the three counters, or'ed.</summary>
    internal static uint Work(byte* manager) => *(uint*)(manager + Work1) | *(uint*)(manager + Work2) | *(uint*)(manager + Work3);

    /// <summary>What a pass without work comes to: the two lists' counts are cleared.</summary>
    internal static void Clear(byte* manager)
    {
        *(uint*)(manager + Count1) = 0;
        *(uint*)(manager + Count2) = 0;
    }
}
