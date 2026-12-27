using System.Runtime.Intrinsics;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The has_idea trigger, asked outside the compiled triggers: a static idea (not one of a character's) is looked for
/// in the country's list of ideas, four entries at a time. What kind of idea a trigger names is remembered on the
/// thread that asked until the game world changes. A character's idea, a scope without a country, and a trigger
/// inside a meta trigger are left to the game.
/// </summary>
internal static unsafe class IdeaScan
{
    [Function(CallingConventions.Microsoft)] internal delegate byte EvalFn(nint self, nint scope);

    private const int PlaceCount = 2048, Politics = 0xF90, Ideas = 0x50, IdeaCount = 0x5C;
    private const ulong Golden = 0x9E3779B97F4A7C15;

    private static JitLayout _game = null!;
    private static IHook<EvalFn>? _hook;
    private static int _epoch = 1;
    private static nint _world, _database;
    [ThreadStatic] private static Cache? _thread;

    /// <summary>
    /// Installs the scan. It hooks the evaluation the compiled triggers' layout is read from, so it comes after
    /// them: the layout is theirs when they are installed.
    /// </summary>
    internal static void Install(Logger log)
    {
        Part.Try(log, "the game's layout for the idea scan", () => _game = TriggerJit.Game ?? JitLayout.Resolve());
        if (_game == null) return;
        Part.Try(log, "the has_idea trigger's scan", () => _hook = Patches.Hook<EvalFn>(_game.HasIdea, Evaluate));
    }

    private static byte Evaluate(nint self, nint scope)
    {
        var original = _hook!.OriginalFunction;
        if (self == 0 || scope == 0 || TriggerJit.InMeta || _game.GameState == 0) return original(self, scope);
        var state = *(nint*)_game.GameState;
        if (state == 0) return original(self, scope);
        var database = *(nint*)(state + _game.IdeaDatabase);
        if (database == 0) return original(self, scope);

        var epoch = Volatile.Read(ref _epoch);
        var cache = _thread ??= new Cache();
        ref var place = ref cache.Places[PlaceOf(self)];
        nint idea;
        if (place.Trigger == self && place.Database == database && place.Epoch == epoch) idea = place.Idea;
        else
        {
            // A static idea: the token names no character idea, the trigger wants the kind at +0x198 to be 1, and the idea is there and set up.
            idea = ((delegate* unmanaged<nint, nint, byte>)_game.IdeaIsCharacter)(database, self + 0xA0) != 0 || *(sbyte*)(self + 0x198) != 1 ? 0 : *(nint*)(self + 0xC8);
            if (idea < 0x10000 || *(byte*)(idea + 0x38) == 0) idea = 0;
            // A trigger built on the stack is gone by the next call: it is not remembered.
            if (!TriggerJit.OnStack(self))
            {
                place.Trigger = self;
                place.Database = database;
                place.Idea = idea;
                place.Epoch = epoch;
            }
        }
        if (idea == 0) return original(self, scope);

        // The scope's country: the tag's index from the game state's table, then its country array.
        var tag = *(int*)(scope + 8);
        if (tag <= 0 || tag >= *(int*)(state + _game.TagToIndex + 0x0C)) return original(self, scope);
        var tags = *(nint*)(state + _game.TagToIndex);
        if (tags == 0) return original(self, scope);
        var index = *(int*)(tags + tag * 4);
        if (index < 0 || index >= *(int*)(state + _game.Countries + 0x0C)) return original(self, scope);
        var countries = *(nint*)(state + _game.Countries);
        if (countries == 0) return original(self, scope);
        var politics = *(nint*)(*(nint*)(countries + index * 8) + Politics);
        if (politics == 0) return 0;
        var count = *(int*)(politics + IdeaCount);
        return count <= 0 ? (byte)0 : Holds(*(nint*)(politics + Ideas), count, idea);
    }

    /// <summary>
    /// Notes which game world is loaded, on every frame and tick: when another one is, or its ideas' database
    /// moves, what was remembered of the triggers is not used again.
    /// </summary>
    internal static void Poll()
    {
        if (_game == null) return;
        var state = _game.GameState != 0 ? *(nint*)_game.GameState : 0;
        var database = state != 0 ? *(nint*)(state + _game.IdeaDatabase) : 0;
        if (state == _world && database == _database) return;
        _world = state;
        _database = database;
        Interlocked.Increment(ref _epoch);
    }

    /// <summary>The place a trigger's memory is remembered in, from its address.</summary>
    internal static int PlaceOf(nint trigger) => (int)((((ulong)trigger >> 4) * Golden) >> 53) & (PlaceCount - 1);

    /// <summary>Whether the pointer array of <paramref name="count"/> entries holds <paramref name="target"/>: four at a time, then two, then one.</summary>
    internal static byte Holds(nint array, int count, nint target)
    {
        if (array == 0 || count <= 0) return 0;
        var entries = (long*)array;
        var wanted = Vector128.Create((long)target);
        var i = 0;
        for (; i + 4 <= count; i += 4)
            if (Vector128.EqualsAny(Vector128.LoadUnsafe(ref entries[i]), wanted) || Vector128.EqualsAny(Vector128.LoadUnsafe(ref entries[i + 2]), wanted)) return 1;
        for (; i + 2 <= count; i += 2)
            if (Vector128.EqualsAny(Vector128.LoadUnsafe(ref entries[i]), wanted)) return 1;
        return i < count && entries[i] == (long)target ? (byte)1 : (byte)0;
    }

    private struct Place
    {
        internal nint Trigger, Database, Idea;
        internal int Epoch;
    }

    private sealed class Cache
    {
        internal readonly Place[] Places = new Place[PlaceCount];
    }
}
