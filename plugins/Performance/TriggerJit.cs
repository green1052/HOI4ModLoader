using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using unsafe Code = delegate* unmanaged<nint, nint, byte>;

namespace Performance;

/// <summary>
/// And, nor and or triggers (the <c>and = { ... }</c> blocks of the game's scripts) evaluated from generated machine
/// code instead of the game's loop over their parts. A trigger met ten times in a row is compiled once: nested blocks
/// of the same kind are flattened, read-only leaf triggers (a tag, a government, an idea, a technology...) are looked
/// up without a call, and a cheap part that fails comes before a dear one. The code gives what the game's own loop
/// gives; whatever it cannot vouch for it hands to the game.
/// </summary>
internal static unsafe partial class TriggerJit
{
    [Function(CallingConventions.Microsoft)] internal delegate byte EvalFn(nint self, nint scope);
    [Function(CallingConventions.Microsoft)] internal delegate ulong TwoFn(nint a, nint b);
    [Function(CallingConventions.Microsoft)] internal delegate ulong FourFn(nint a, nint b, nint c, nint d);
    [Function(CallingConventions.Microsoft)] internal delegate ulong SixFn(nint a, nint b, nint c, nint d, nint e, nint f);
    [Function(CallingConventions.Microsoft)] internal delegate ulong SevenFn(nint a, nint b, nint c, nint d, nint e, nint f, nint g);

    /// <summary>A compiled trigger's place in the table: written under a sequence number that is odd while it is.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Entry
    {
        internal int Seq;
        internal uint Count;
        internal nint Code, Trigger, Children;
        internal ulong Print;
        internal uint EpochMode;
    }

    private const int Sets = 16384, Ways = 4, Stripes = 64, Hot = 10, MostParts = 64;
    private const ulong Golden = 0x9E3779B97F4A7C15, FnvPrime = 0x100000001B3, FnvBasis = 0xCBF29CE484222325, CountMask = 0xFFFF;

    // The game builds meta triggers and effects while it evaluates them: inside them nothing is compiled.
    [ThreadStatic] private static int _metaDepth;

    private static JitLayout _game = null!;
    private static Entry* _table;
    private static ulong* _hot;
    private static readonly object[] _stripes = [.. Enumerable.Range(0, Stripes).Select(_ => new object())];
    private static uint _epoch = 1;
    private static int _resetting;
    private static nint _world, _worldCountries, _worldTags;

    /// <summary>The game's layout the triggers were given (the idea scan takes it over); null while they are not installed.</summary>
    internal static JitLayout? Game => _game;

    private static IHook<EvalFn>? _and, _nor, _or;

    /// <summary>Installs the compiled triggers, each piece on its own: what fails is logged and off.</summary>
    internal static void Install(Logger log)
    {
        Part.Try(log, "the game's layout for compiled triggers", () => _game = JitLayout.Resolve());
        if (_game == null) return;
        _table = (Entry*)NativeMemory.AllocZeroed((nuint)(Sets * Ways * sizeof(Entry)));
        _hot = (ulong*)NativeMemory.AllocZeroed((nuint)(Sets * 2 * sizeof(ulong)));
        Part.Try(log, "compiled and, nor and or triggers", () =>
        {
            _and = Patches.Hook<EvalFn>(Sig.Find(Signatures.AndTrigger), And);
            _nor = Patches.Hook<EvalFn>(Sig.Find(Signatures.NorTrigger), Nor);
            _or = Patches.Hook<EvalFn>(Sig.Find(Signatures.OrTrigger), Or);
        });
        Part.Try(log, "the guards around meta triggers and effects", InstallMetaGuards);
    }

    private static byte And(nint self, nint scope) => Evaluate(self, scope, 0);
    private static byte Nor(nint self, nint scope) => Evaluate(self, scope, 1);
    private static byte Or(nint self, nint scope) => Evaluate(self, scope, 2);

    private static void InstallMetaGuards()
    {
        var trigger = Sig.VTable(Signatures.MetaTriggerClass);
        var effect = Sig.VTable(Signatures.MetaEffectClass);
        IHook<EvalFn>? eval = null;
        eval = Patches.Hook<EvalFn>(*(nint*)(trigger + 22 * 8), (self, scope) => { _metaDepth++; try { return eval!.OriginalFunction(self, scope); } finally { Leave(); } });
        IHook<SevenFn>? seven = null;
        seven = Patches.Hook<SevenFn>(*(nint*)(trigger + 11 * 8), (a, b, c, d, e, f, g) => { _metaDepth++; try { return seven!.OriginalFunction(a, b, c, d, e, f, g); } finally { Leave(); } });
        IHook<SixFn>? six = null;
        six = Patches.Hook<SixFn>(*(nint*)(trigger + 12 * 8), (a, b, c, d, e, f) => { _metaDepth++; try { return six!.OriginalFunction(a, b, c, d, e, f); } finally { Leave(); } });
        IHook<TwoFn>? execute = null;
        execute = Patches.Hook<TwoFn>(*(nint*)(effect + 13 * 8), (self, scope) => { _metaDepth++; try { return execute!.OriginalFunction(self, scope); } finally { Leave(); } });
        IHook<FourFn>? four = null;
        four = Patches.Hook<FourFn>(*(nint*)(effect + 8 * 8), (a, b, c, d) => { _metaDepth++; try { return four!.OriginalFunction(a, b, c, d); } finally { Leave(); } });
    }

    private static void Leave()
    {
        if (_metaDepth > 0) _metaDepth--;
    }

    // ---- the world: everything compiled belongs to the game world it was compiled in ----

    /// <summary>Whether the compiled triggers are being forgotten right now: the formulas stand back then too.</summary>
    internal static bool Resetting => Volatile.Read(ref _resetting) != 0;

    /// <summary>Whether this thread is inside a meta trigger or effect: the formulas stand back there too.</summary>
    internal static bool InMeta => _metaDepth != 0;

    /// <summary>
    /// Notes which game world is loaded, on every frame and tick: when another one is, or its countries or its tag
    /// table move, everything compiled for the old one is forgotten.
    /// </summary>
    internal static void Poll()
    {
        if (_game == null) return;
        var state = _game.GameState != 0 ? *(nint*)_game.GameState : 0;
        if (state == 0 && _world == 0) return;
        var countries = state != 0 && _game.Countries != 0 ? *(nint*)(state + _game.Countries) : 0;
        var tags = state != 0 && _game.TagToIndex != 0 ? *(nint*)(state + _game.TagToIndex) : 0;
        var moved = _worldCountries != 0 && countries != 0 && countries != _worldCountries || _worldTags != 0 && tags != 0 && tags != _worldTags;
        if (state == _world && !moved) return;
        _world = state;
        _worldCountries = countries;
        _worldTags = tags;
        Reset();
    }

    private static void Reset()
    {
        Volatile.Write(ref _resetting, 1);
        var taken = 0;
        try
        {
            for (; taken < Stripes; taken++) Monitor.Enter(_stripes[taken]);
            var next = (Volatile.Read(ref _epoch) + 1) & 0x3FFFFFFF;
            Volatile.Write(ref _epoch, next == 0 ? 1 : next);
            NativeMemory.Clear(_hot, (nuint)(Sets * 2 * sizeof(ulong)));
            for (var i = 0; i < Sets * Ways; i++)
            {
                var entry = _table + i;
                Interlocked.Increment(ref entry->Seq);
                Volatile.Write(ref entry->Code, 0);
                entry->Trigger = 0;
                entry->Children = 0;
                entry->Count = 0;
                entry->Print = 0;
                entry->EpochMode = 0;
                Interlocked.Increment(ref entry->Seq);
            }
        }
        finally
        {
            while (taken > 0) Monitor.Exit(_stripes[--taken]);
            Volatile.Write(ref _resetting, 0);
        }
        FormulaJit.Forget();
    }

    // ---- one evaluation ----

    private static byte Evaluate(nint self, nint scope, byte mode)
    {
        if (_metaDepth != 0) return Hoisted(self, scope, mode);
        var count = *(int*)(self + 0x14);
        if (count <= 0) return (byte)(mode == 2 ? 0 : 1);
        var children = *(nint*)(self + 8);
        // Left to the game: a trigger built on the stack, one the game marks (bit 11 at +0x24), one met while it
        // profiles or logs triggers, one on a thread without the game's context, and one whose parts cannot be told apart.
        if (OnStack(self) || (*(uint*)(self + 0x24) & 0x800) != 0 || children < 0x10000 || Logging() || !ThreadReady() || !Print(children, count, out var print))
            return Hoisted(children, count, mode, scope);

        var epoch = Volatile.Read(ref _epoch);
        var epochMode = (epoch << 2) | (uint)mode;
        var set = Set(self, mode);
        var sawEmpty = false;
        var sawStale = false;
        for (var w = 0; w < Ways; w++)
        {
            var entry = _table + set * Ways + w;
            var seq = Volatile.Read(ref entry->Seq);
            if ((seq & 1) != 0) continue;
            var code = Volatile.Read(ref entry->Code);
            var trigger = entry->Trigger;
            var parts = entry->Children;
            var partCount = entry->Count;
            var entryPrint = entry->Print;
            var entryEpochMode = entry->EpochMode;
            Interlocked.MemoryBarrier();
            if (Volatile.Read(ref entry->Seq) != seq) continue;
            if (code == 0 || (entryEpochMode >> 2) != epoch) { sawEmpty = true; continue; }
            if (code == 1) sawEmpty = true;
            if (trigger != self || parts != children || partCount != (uint)count || entryEpochMode != epochMode) continue;
            if (entryPrint != print) { sawStale = true; continue; }
            if (code > 1) return ((Code)code)(self, scope);
            return Hoisted(children, count, mode, scope);
        }
        if (sawEmpty || sawStale) return Compile(self, scope, mode, set, children, count, epoch, epochMode, print);
        return Hoisted(children, count, mode, scope);
    }

    /// <summary>
    /// A trigger met often enough takes a way of its set, an empty one, or one whose address was reused for other
    /// parts, or one that could not be compiled; then its code runs, or the game's loop.
    /// </summary>
    private static byte Compile(nint self, nint scope, byte mode, int set, nint children, int count, uint epoch, uint epochMode, ulong print)
    {
        nint code = 0;
        if (Met(_hot + set * 2, self, Hot) < Hot) return Hoisted(children, count, mode, scope);
        lock (_stripes[set & (Stripes - 1)])
        {
            if (Volatile.Read(ref _epoch) != epoch) return Hoisted(children, count, mode, scope);
            var empty = -1;
            var stale = -1;
            var sentinel = -1;
            var found = -1;
            for (var w = 0; w < Ways; w++)
            {
                var entry = _table + set * Ways + w;
                var held = Volatile.Read(ref entry->Code);
                if (held == 0 || (entry->EpochMode != epochMode && (entry->EpochMode >> 2) != epoch)) { if (empty < 0) empty = w; }
                else if (entry->Trigger == self && entry->Children == children && entry->Count == (uint)count && entry->EpochMode == epochMode)
                {
                    if (entry->Print == print) { found = w; break; }
                    if (stale < 0) stale = w;
                }
                else if (held == 1 && sentinel < 0) sentinel = w;
            }
            if (found >= 0)
            {
                var held = Volatile.Read(ref (_table + set * Ways + found)->Code);
                code = held > 1 ? held : 0;
            }
            else
            {
                var target = stale >= 0 ? stale : empty >= 0 ? empty : sentinel;
                if (target >= 0)
                {
                    code = Generate(self, mode);
                    // The parts changed while the code was made: it is not this trigger's.
                    if (code != 0 && (!Print(children, count, out var again) || again != print)) code = 0;
                    if (code != 0 || empty >= 0 || stale >= 0)
                    {
                        var entry = _table + set * Ways + target;
                        Interlocked.Increment(ref entry->Seq);
                        Volatile.Write(ref entry->Code, 0);
                        entry->Trigger = self;
                        entry->Children = children;
                        entry->Count = (uint)count;
                        entry->Print = print;
                        entry->EpochMode = epochMode;
                        Volatile.Write(ref entry->Code, code != 0 ? code : 1);
                        Interlocked.Increment(ref entry->Seq);
                    }
                }
            }
        }
        return code != 0 ? ((Code)code)(self, scope) : Hoisted(children, count, mode, scope);
    }

    /// <summary>The set a trigger's ways live in, by its address and the compound kind it is asked as.</summary>
    internal static int Set(nint self, byte mode) => (int)((((ulong)self >> 4) ^ (ulong)mode * 0x517CC1B727220A95) * Golden >> 50) & (Sets - 1);

    /// <summary>
    /// Tells a compound trigger's parts apart: over each part's address, its vtable and its first 16 bytes. False when
    /// a part is unusable (then nothing is compiled).
    /// </summary>
    internal static bool Print(nint children, int count, out ulong print)
    {
        print = 0;
        if (count <= 0 || count > MostParts) return false;
        var h = FnvBasis ^ ((ulong)(uint)count * Golden);
        var parts = (nint*)children;
        for (var i = 0; i < count; i++)
        {
            var part = parts[i];
            if (part < 0x10000 || OnStack(part)) return false;
            var vtable = *(nint*)part;
            if (vtable < 0x10000) return false;
            h = (h ^ (ulong)part) * FnvPrime;
            h = (h ^ (ulong)vtable) * FnvPrime;
            h = (h ^ *(ulong*)(part + 8)) * FnvPrime;
            h = (h ^ *(ulong*)(part + 16)) * FnvPrime;
        }
        h ^= h >> 30;
        h *= 0xBF58476D1CE4E5B9;
        h ^= h >> 27;
        h *= 0x94D049BB133111EB;
        h ^= h >> 31;
        print = h != 0 ? h : 1;
        return true;
    }

    /// <summary>
    /// Notes that <paramref name="trigger"/> was met again and tells how many times in a row, counted to
    /// <paramref name="threshold"/> in whichever of the set's two slots holds it; a slot that is free, or the one
    /// counted lower, starts over at 1.
    /// </summary>
    internal static int Met(ulong* slots, nint trigger, int threshold)
    {
        var tag = ((ulong)trigger >> 3) << 16;
        var seen = Volatile.Read(ref slots[0]);
        if ((seen & ~CountMask) == tag) return Bump(ref slots[0], seen, tag, threshold);
        seen = Volatile.Read(ref slots[1]);
        if ((seen & ~CountMask) == tag) return Bump(ref slots[1], seen, tag, threshold);
        seen = Volatile.Read(ref slots[0]);
        if (seen == 0 && Interlocked.CompareExchange(ref slots[0], tag | 1UL, seen) == seen) return 1;
        seen = Volatile.Read(ref slots[1]);
        if (seen == 0 && Interlocked.CompareExchange(ref slots[1], tag | 1UL, seen) == seen) return 1;
        var first = Volatile.Read(ref slots[0]);
        var second = Volatile.Read(ref slots[1]);
        var colder = (first & CountMask) <= (second & CountMask) ? 0 : 1;
        var held = colder == 0 ? first : second;
        var count = held & CountMask;
        Interlocked.CompareExchange(ref slots[colder], count <= 1 ? tag | 1UL : (held & ~CountMask) | (count - 1), held);
        return count <= 1 ? 1 : 0;
    }

    private static int Bump(ref ulong slot, ulong seen, ulong tag, int threshold)
    {
        var count = (seen & CountMask) < 0xFFFF ? (seen & CountMask) + 1 : 0xFFFFUL;
        Interlocked.CompareExchange(ref slot, count >= (ulong)threshold ? 0UL : tag | count, seen);
        return (int)count;
    }

    /// <summary>Whether the address lies in the calling thread's stack: a trigger built there is not compiled.</summary>
    internal static bool OnStack(nint address)
    {
        var teb = Instructions.ThreadBlock();
        return address >= *(nint*)(teb + 0x10) && address < *(nint*)(teb + 8);
    }

    private static bool Logging() =>
        _game.ProfilingFlag != 0 && *(byte*)_game.ProfilingFlag != 0 || _game.TriggerLogFlag != 0 && *(byte*)_game.TriggerLogFlag != 0;

    /// <summary>Whether the thread has the game's context (its thread local storage, then the pointer at +0x28): the leaves read through it.</summary>
    private static bool ThreadReady()
    {
        if (_game.TlsIndex == 0) return true;
        var slots = *(nint*)(Instructions.ThreadBlock() + 0x58);
        var context = slots == 0 ? 0 : *(nint*)(slots + _game.TlsIndex * 8);
        return context != 0 && *(nint*)(context + 0x28) != 0;
    }

    // ---- the game's own loop, for everything not compiled ----

    private static byte Hoisted(nint self, nint scope, byte mode)
    {
        var count = *(int*)(self + 0x14);
        return count <= 0 ? (byte)(mode == 2 ? 0 : 1) : Hoisted(*(nint*)(self + 8), count, mode, scope);
    }

    /// <summary>
    /// What the game's own loop gives: each part is asked (vtable slot 3) and, when its answer could end the
    /// trigger, asked whether it may (slot 2).
    /// </summary>
    private static byte Hoisted(nint children, int count, byte mode, nint scope)
    {
        var parts = (nint*)children;
        for (var i = 0; i < count; i++)
        {
            var part = parts[i];
            var vtable = *(nint**)part;
            var answer = ((delegate* unmanaged<nint, nint, byte>)vtable[3])(part, scope);
            if (mode == 0 ? answer == 0 : answer != 0)
                if (((delegate* unmanaged<nint, byte>)vtable[2])(part) == 0) return (byte)(mode == 2 ? 1 : 0);
        }
        return (byte)(mode == 2 ? 0 : 1);
    }

    /// <summary>Whether the pointer array of <paramref name="count"/> entries holds <paramref name="target"/>: two at a time.</summary>
    [UnmanagedCallersOnly]
    private static byte Holds(nint array, int count, nint target)
    {
        if (array == 0 || count <= 0) return 0;
        var entries = (nint*)array;
        var wanted = Vector128.Create(target);
        var i = 0;
        for (; i + 2 <= count; i += 2)
            if (Vector128.Equals(Vector128.LoadUnsafe(ref entries[i]), wanted).ExtractMostSignificantBits() != 0) return 1;
        return i < count && entries[i] == target ? (byte)1 : (byte)0;
    }
}
