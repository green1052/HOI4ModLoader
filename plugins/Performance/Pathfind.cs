using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;

namespace Performance;

/// <summary>
/// Two of the game's pathfinders, the navy's and the states', made their memory anew for every search. Each now searches
/// on what the thread that asks keeps between searches: its stamps, nodes and heap, and for the navy a compact graph of
/// the map, made over when the map changes. The orders are the game's own, so the paths come out the same; the navy's
/// also refuses at once what cannot be reached, and takes a path found this hour again while its ports are still there.
/// </summary>
internal sealed unsafe partial class Pathfind
{
    private static JitLayout _game = null!;
    // What the searches refuse at once and what they take again, each on its own setting.
    private static bool _navalRefusals, _navalMemory, _stateRefusals;
    private static nint _seaDist, _passes, _reconstruct;
    private static NavalCalls _calls;
    private static ulong _session = 2, _hour = 1;
    private static nint _world, _countries, _tags;
    private IHook<NavalFn>? _naval;
    private IHook<TraverseFn>? _traverse;
    private IHook<StateFn>? _state;

    /// <summary>Installs the two pathfinders, each on its own: one whose code is not as expected stays off.</summary>
    internal void Install(Logger log, Frames frames, bool naval, bool state, bool navalRefusals, bool navalMemory, bool stateRefusals)
    {
        _navalRefusals = navalRefusals;
        _navalMemory = navalMemory;
        _stateRefusals = stateRefusals;
        Part.Try(log, "the game's layout for the pathfinders", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        if (naval) Part.Try(log, "the navy's pathfinder", () =>
        {
            var at = Sig.Find(Signatures.NavalPath);
            var (begin, end) = Sig.Function(at);
            var (distances, reconstruct, traverse) = ReadNaval(begin, end);
            var (checkBegin, checkEnd) = Sig.Function(traverse);
            var (canalOk, hasPort) = ReadTraverse(checkBegin, checkEnd);
            foreach (var target in new[] { reconstruct, traverse, canalOk, hasPort })
                if (!Image.Game.InCode(target, 1)) throw new InvalidOperationException("the navy's pathfinder does not call into the game's code");
            if (!Image.Game.InData(distances, 8)) throw new InvalidOperationException("the navy's pathfinder does not read a global for the sea distances");
            _seaDist = distances;
            _calls = new NavalCalls((delegate* unmanaged<nint, nint, byte>)canalOk, (delegate* unmanaged<nint, nint>)hasPort, (delegate* unmanaged<Node24*, nint, int, void>)reconstruct);
            _naval = Patches.Hook<NavalFn>(at, Naval);
            _traverse = Patches.Hook<TraverseFn>(traverse, (from, to, ctx) => Traverse(from, to, ctx, _calls));
        });
        if (state) Part.Try(log, "the states' pathfinder", () =>
        {
            var at = Sig.Find(Signatures.StatePath);
            var (begin, end) = Sig.Function(at);
            var (reconstruct, distances) = ReadState(begin, end);
            if (!Image.Game.InCode(reconstruct, 1)) throw new InvalidOperationException("the states' pathfinder does not call into the game's code");
            if (!Image.Game.InData(distances, 8)) throw new InvalidOperationException("the states' pathfinder does not read a global for the sea distances");
            _reconstruct = reconstruct;
            _seaDist = distances;
            _passes = Sig.Find(Signatures.StatePasses);
            _state = Patches.Hook<StateFn>(at, State);
        });
        // The game's own passes check, for the callers that do not go through the search: answered the same way.
        if (state && _state != null) Part.Try(log, "the passes check between states", () => _check = Patches.Hook<PassesFn>(_passes, Passes));
        if (_naval == null && _state == null) return;
        // The graph and the shared land are of one game world, and a remembered path lasts an hour: both watch the frames and the ticks.
        frames.Watched += Poll;
        var ticked = TaskThreads.HourlyTicked;
        TaskThreads.HourlyTicked = (started, ended) =>
        {
            ticked?.Invoke(started, ended);
            Interlocked.Increment(ref _hour);
        };
    }

    /// <summary>
    /// Where the states' pathfinder's code in [<paramref name="from"/>, <paramref name="to"/>) writes a found way: the call made
    /// with 1 in r8d and the out path in rdx (mov r8d,1; mov rdx,[..]; mov rcx,rax; call), which the function follows with
    /// mov bl,1; and the global it reads the sea distances from (mov rax,[..]; mov ecx,[rax+40h]).
    /// </summary>
    internal static (nint Reconstruct, nint Distances) ReadState(nint from, nint to)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        ReadOnlySpan<byte> opcode = [0x41, 0xB8, 0x01, 0, 0, 0, 0x48, 0x8B, 0xD0, 0x49, 0x8B, 0xCD, 0xE8];
        for (var i = 0; i + 20 <= code.Length; i++)
            if (code.Slice(i, opcode.Length).SequenceEqual(opcode))
            {
                if (code[i + 17] != 0xB3 || code[i + 18] != 0x01) throw new InvalidOperationException("the states' pathfinder does not end a found way as expected");
                return (from + i + opcode.Length + 5 + MemoryMarshal.Read<int>(code[(i + opcode.Length)..]), Global(from, to, [0x8B, 0x48, 0x40]));
            }
        throw new InvalidOperationException("the states' pathfinder does not show how it writes a found way");
    }

    /// <summary>The global the first `mov rax,[rip+d]` in [<paramref name="from"/>, <paramref name="to"/>) reads that the <paramref name="after"/> bytes follow: the sea distances, whose map width is read.</summary>
    private static nint Global(nint from, nint to, byte[] after)
    {
        ReadOnlySpan<byte> code = new((void*)from, (int)(to - from));
        for (var i = 0; i + 7 + after.Length <= code.Length; i++)
            if (code[i] == 0x48 && code[i + 1] == 0x8B && code[i + 2] == 0x05 && code.Slice(i + 7, after.Length).SequenceEqual(after))
                return from + i + 7 + MemoryMarshal.Read<int>(code[(i + 3)..]);
        throw new InvalidOperationException("the pathfinder does not show the sea distances");
    }

    /// <summary>Notes which game world is loaded, on every frame: when another one is, nothing remembered of the map is used again.</summary>
    private static void Poll()
    {
        var state = _game.GameState != 0 ? *(nint*)_game.GameState : 0;
        var countries = state != 0 ? *(nint*)(state + _game.Countries) : 0;
        var tags = state != 0 ? *(nint*)(state + _game.TagToIndex) : 0;
        if (state == _world && countries == _countries && tags == _tags) return;
        _world = state;
        _countries = countries;
        _tags = tags;
        Interlocked.Add(ref _session, 2);
        Interlocked.Increment(ref _hour);
    }
}
