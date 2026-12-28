using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// Nine worker lambdas of the game's parallel loops take one stride of the shared cursor at a time, a locked add
/// each: four of the supply update (the node sort, the countries' provinces, their update and the provinces'
/// modifier), three over the supply nodes (the flags, the flow and the reset), an army's members and the strategic
/// air wings. From a least number of items on, the stride the lambda reads from its range is made the bigger of
/// itself and a share of the loop (a 64th or a 32th, at most a cap), and put back when the lambda is done: the
/// game's own lambda then takes fewer, larger shares. Every item is still worked on once, by the game's own code.
/// </summary>
internal sealed unsafe class SupplyBatch
{
    [Function(CallingConventions.Microsoft)] internal delegate void WorkerFn(nint task);

    private const int Count = 0x18, Stride = 0x20;
    private readonly List<IHook<WorkerFn>> _hooks = [];

    /// <summary>
    /// The step a lambda takes per share: its stride (one when that is not positive), or from <paramref name="least"/>
    /// items on the bigger of it and the loop's length shifted down, at most <paramref name="cap"/>.
    /// </summary>
    internal static int Step(int total, int stride, int least, int shift, int cap)
    {
        var step = stride > 0 ? stride : 1;
        if (total >= least) step = Math.Max(step, Math.Min(total >> shift, cap));
        return step;
    }

    /// <summary>The cap of the army's members: 16 from 512 items on, else 8.</summary>
    internal static int ArmyCap(int total) => total >= 512 ? 16 : 8;

    /// <summary>Installs the lambdas, each on its own: one whose code is not as expected stays as it was.</summary>
    internal void Install(Logger log, bool supply, bool units)
    {
        if (supply)
        {
            // The four of the supply update: a 64th, at most 64 (the sort and the modifier) or 32, from 128 items on.
            One(log, "the supply sort lambda", Signatures.SupplySortLambda, 128, 6, 64);
            One(log, "the supply countries' provinces lambda", Signatures.SupplyCountryProvincesLambda, 128, 6, 32);
            One(log, "the supply countries' update lambda", Signatures.SupplyCountryUpdateLambda, 128, 6, 32);
            One(log, "the supply provinces' modifier lambda", Signatures.SupplyProvinceModifierLambda, 128, 6, 64);
            // The three over the nodes: the flags a 64th at most 64, the flow and the reset a 128th at most 16, from 256 items on.
            One(log, "the supply flags lambda", Signatures.SupplyFlagsLambda, 256, 6, 64);
            One(log, "the supply flow lambda", Signatures.SupplyFlowLambda, 256, 7, 16);
            One(log, "the supply reset lambda", Signatures.SupplyResetLambda, 256, 7, 16);
        }
        if (units)
        {
            // From 64 items on: the army's members a 32th at most 16 or 8, the strategic air wings a 32th at most 8.
            One(log, "the army members lambda", Signatures.ArmyMemberLambda, 64, 5, -1);
            One(log, "the strategic air lambda", Signatures.StrategicAirLambda, 64, 5, 8);
        }
    }

    /// <summary>
    /// The lambda's head: the pattern lies in its body, the piece the head falls into once it has taken from the
    /// cursor, so the head is the function that ends where the body begins. A cap below zero names the army's, which
    /// depends on the loop's length.
    /// </summary>
    private void One(Logger log, string name, string pattern, int least, int shift, int cap) =>
        Part.Try(log, name, () =>
        {
            var (begin, _) = Sig.Function(Sig.Find(pattern));
            var (head, till) = Sig.Function(begin - 1);
            if (begin == 0 || till != begin || !TakesCursor(head)) throw new InvalidOperationException("the lambda's head does not end where its body begins");
            IHook<WorkerFn> hook = null!;
            hook = Patches.Hook<WorkerFn>(head, task => Widen(hook, task, least, shift, cap));
            hook.Activate();
            _hooks.Add(hook);
        });

    /// <summary>Whether a function takes from its cursor with a locked add in its first 0x48 bytes.</summary>
    internal static bool TakesCursor(nint at)
    {
        var code = (byte*)at;
        for (var i = 0; i + 4 <= 0x48; i++)
            if (code[i] == 0xF0 && (code[i + 1] == 0x0F && code[i + 2] == 0xC1 || (code[i + 1] & 0xF0) == 0x40 && code[i + 2] == 0x0F && code[i + 3] == 0xC1)) return true;
        return false;
    }

    /// <summary>
    /// A worker's lambda: the game's own, with the stride of its range widened for it and put back after. Shares of
    /// any size together leave every item to one worker, for the cursor only moves on.
    /// </summary>
    private static void Widen(IHook<WorkerFn> hook, nint task, int least, int shift, int cap)
    {
        var context = *(nint*)(task + 8);
        var total = *(int*)(context + Count);
        var stride = *(int*)(context + Stride);
        var step = Step(total, stride, least, shift, cap < 0 ? ArmyCap(total) : cap);
        if (step == stride) { hook.OriginalFunction(task); return; }
        Volatile.Write(ref *(int*)(context + Stride), step);
        try { hook.OriginalFunction(task); }
        finally { Volatile.Write(ref *(int*)(context + Stride), stride); }
    }
}
