using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The game's theatre manager can bundle its work: between its BeginBundle and EndBundle the changes to provinces
/// pile up, and the theatres are rebuilt once at the end instead of after every change. An event fired at once, an
/// event option chosen, and three calls of a peace conference that hand provinces over (an occupation returned
/// between two countries, a state's occupation returned, a state's controller set) run inside such a bundle, on
/// the main thread. While a bundle is being closed, the game state is not there, or the manager's two counters are
/// out of range or say it is locked, the game's own code runs as it is.
/// </summary>
internal sealed unsafe class TheatreBatch
{
    [Function(CallingConventions.Microsoft)] internal delegate void EventFn(nint evt, nint scope);
    [Function(CallingConventions.Microsoft)] internal delegate nint OptionFn(nint command, nint a2, nint a3, nint a4);
    [Function(CallingConventions.Microsoft)] internal delegate void ReturnOccupationFn(nint tagA, byte flagA, nint tagB, byte flagB);
    [Function(CallingConventions.Microsoft)] internal delegate void StateReturnOccupationFn(nint state, nint tag, byte flag);
    [Function(CallingConventions.Microsoft)] internal delegate void SetControllerFn(nint state, uint tag, byte updateProvinces, byte flag);

    /// <summary>The manager's two counters: each a count with a byte at +5 that says the manager is locked.</summary>
    internal readonly record struct Counters(nint First, nint Second);

    // Where EndBundle reads a counter (mov reg,[rip+disp]; dec reg) within its first 0x28 bytes, BeginBundle raises it (inc dword [rip+disp]) within 0x80 bytes, and the byte that says the manager is locked.
    private const int Locked = 5, MostBundled = 4096;

    internal static Counters Bundle;
    /// <summary>The thread the plugins load on: the game's main thread.</summary>
    internal static uint MainThread;
    /// <summary>The slot holding the game state.</summary>
    internal static nint GameState;
    /// <summary>While EndBundle runs on this thread: nothing it calls may open a bundle, since the counters are being closed.</summary>
    [ThreadStatic] internal static bool InEnd;

    private static delegate* unmanaged<void> _begin, _end;
    private IHook<EventFn>? _event;
    private IHook<OptionFn>? _option;
    private IHook<ReturnOccupationFn>? _returnOccupation;
    private IHook<StateReturnOccupationFn>? _stateReturnOccupation;
    private IHook<SetControllerFn>? _setController;

    internal void Install(Logger log) => Part.Try(log, "the theatre bundle", () =>
    {
        var begin = Sig.Find(Signatures.TheatreBeginBundle);
        var end = Sig.Find(Signatures.TheatreEndBundle);
        Bundle = Read(begin, end);
        if (!Image.Game.InData(Bundle.First, 8) || !Image.Game.InData(Bundle.Second, 8))
            throw new InvalidOperationException("the theatre manager's counters are not in the game's data");
        GameState = (TriggerJit.Game ?? JitLayout.Resolve()).GameState;
        MainThread = Kernel.GetCurrentThreadId();
        _begin = (delegate* unmanaged<void>)begin;
        _end = (delegate* unmanaged<void>)end;
        _event = Patches.Hook<EventFn>(Sig.Find(Signatures.EventExecImmediate), Event);
        _option = Patches.Hook<OptionFn>(Sig.Find(Signatures.SelectEventOption), Option);
        _returnOccupation = Patches.Hook<ReturnOccupationFn>(Sig.Find(Signatures.PeaceReturnOccupation), ReturnOccupation);
        _stateReturnOccupation = Patches.Hook<StateReturnOccupationFn>(Sig.Find(Signatures.StateReturnOccupation), StateReturnOccupation);
        _setController = Patches.Hook<SetControllerFn>(Sig.Find(Signatures.StateSetController), SetController);
    });

    /// <summary>
    /// The manager's two counters as EndBundle lowers them within its first 0x28 bytes (mov reg,[rip+disp]; dec reg)
    /// and BeginBundle raises them (inc dword [rip+disp] within 0x80 bytes). Throws when the game's code is not shaped
    /// that way.
    /// </summary>
    internal static Counters Read(nint begin, nint end)
    {
        static bool Is(byte* at, int offset, params byte[] opcode)
        {
            for (var i = 0; i < opcode.Length; i++)
                if (at[offset + i] != opcode[i]) return false;
            return true;
        }
        var code = (byte*)end;
        nint first = 0, second = 0;
        for (var i = 0; i + 8 <= 0x28; i++)
        {
            if (first == 0 && Is(code, i, 0x8B, 0x0D) && Is(code, i + 6, 0xFF, 0xC9)) first = end + i + 6 + *(int*)(code + i + 2);
            else if (second == 0 && Is(code, i, 0x8B, 0x05) && Is(code, i + 6, 0xFF, 0xC8)) second = end + i + 6 + *(int*)(code + i + 2);
        }
        var raises = 0;
        var raisesCode = (byte*)begin;
        for (var i = 0; i + 6 <= 0x80; i++)
        {
            if (!Is(raisesCode, i, 0xFF, 0x05)) continue;
            var target = begin + i + 6 + *(int*)(raisesCode + i + 2);
            if (target == first) raises |= 1;
            if (target == second) raises |= 2;
        }
        if (first == 0 || second == 0 || first == second || raises != 3) throw new InvalidOperationException("the theatre manager's EndBundle and BeginBundle do not lower and raise the same two counters");
        return new Counters(first, second);
    }

    /// <summary>
    /// Whether a bundle may be opened: on the main thread, outside EndBundle, with the game state there and both
    /// counters in range and not locked.
    /// </summary>
    internal static bool CanEnter(uint thread)
    {
        if (thread != MainThread || InEnd || GameState == 0 || *(nint*)GameState == 0) return false;
        var first = *(int*)Bundle.First;
        var second = *(int*)Bundle.Second;
        if (first < 0 || first > MostBundled || second < 0 || second > MostBundled) return false;
        return *(byte*)(Bundle.First + Locked) == 0 && *(byte*)(Bundle.Second + Locked) == 0;
    }

    private static void Bundled(Action body)
    {
        if (!CanEnter(Kernel.GetCurrentThreadId()))
        {
            body();
            return;
        }
        _begin();
        try { body(); }
        finally { Close(); }
    }

    /// <summary>EndBundle, with the thread marked so that nothing it calls opens a bundle of its own.</summary>
    private static void Close()
    {
        InEnd = true;
        try { _end(); }
        finally { InEnd = false; }
    }

    private void Event(nint evt, nint scope) => Bundled(() => _event!.OriginalFunction(evt, scope));

    private nint Option(nint command, nint a2, nint a3, nint a4)
    {
        if (!CanEnter(Kernel.GetCurrentThreadId())) return _option!.OriginalFunction(command, a2, a3, a4);
        _begin();
        try { return _option!.OriginalFunction(command, a2, a3, a4); }
        finally { Close(); }
    }

    private void ReturnOccupation(nint tagA, byte flagA, nint tagB, byte flagB) => Bundled(() => _returnOccupation!.OriginalFunction(tagA, flagA, tagB, flagB));

    private void StateReturnOccupation(nint state, nint tag, byte flag) => Bundled(() => _stateReturnOccupation!.OriginalFunction(state, tag, flag));

    private void SetController(nint state, uint tag, byte updateProvinces, byte flag) => Bundled(() => _setController!.OriginalFunction(state, tag, updateProvinces, flag));
}
