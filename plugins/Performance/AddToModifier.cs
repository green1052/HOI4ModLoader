using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A country's dynamic modifiers are a container of 64-byte entries. Adding them to the country's modifier asks each
/// entry's trigger under a scope bound to the entry's target, adds the entry's fixed part, and evaluates the entry's
/// values into its cache. The game makes a localisation string and a temporary modifier for every entry, whether or
/// not anyone looks at them. Without a tooltip wanted (the destination's +0xBC) the values go straight into the
/// destination's modifier; with one, the game's own code runs for one entry at a time, as it would have.
/// </summary>
internal sealed unsafe class AddToModifier
{
    [Function(CallingConventions.Microsoft)] internal delegate void AddToFn(nint container, nint destination);

    private const int Entries = 0x28, Count = 0x34, ScopeSize = 0xC0, ScopeParent = 0x18;
    internal const int EntrySize = 0x40, EntryTag = 0x08, EntryState = 0x0C, EntryEnabled = 0x20, EntryCache = 0x28;
    private const int EntryDefinition = 0x18, DefinitionTrigger = 0xA0, DefinitionModifierWrapper = 0xF8, DefinitionModifier = 0x108,
        DefinitionValues = 0x1B8, DefinitionValueCount = 0x1C4, ValueSize = 0xD8, DestinationModifier = 0x10, DestinationBreakdowns = 0xBC,
        DefinitionSize = 0x78, DefinitionFlags = 0x64;
    // Where the game's function calls each helper, from its first byte, and where it reads the modifier definitions' database (add rcx,[rip+disp]).
    private const int ConstructorCall = 0x43, SecondConstructorCall = 0xBC, SetCountryCall = 0x60, SetObjectCall = 0x7A, SetIntCall = 0x92,
        SetPairCall = 0xB3, IsEmptyCall = 0x1F4, AddModifierCall = 0x21D, EvaluateCall = 0x36E, AddSingleCall = 0x3AE, DestructorCall = 0x4BC,
        SecondDestructorCall = 0x4C9, DefinitionsRead = 0x417;

    private IHook<AddToFn>? _hook;
    private nint _definitions;
    private delegate* unmanaged<nint, nint> _scopeConstructor;
    private delegate* unmanaged<nint, void> _scopeDestructor;
    private delegate* unmanaged<nint, nint, byte, void> _setCountry, _setObject;
    private delegate* unmanaged<nint, int, byte, void> _setInt;
    private delegate* unmanaged<nint, long, byte, void> _setPair;
    private delegate* unmanaged<nint, byte> _isEmpty;
    private delegate* unmanaged<nint, nint, long, int, nint, void> _addModifier;
    private delegate* unmanaged<nint, nint, long, void> _addSingle;
    private delegate* unmanaged<nint, nint, nint, nint, byte, nint> _evaluate;

    internal void Install(Logger log) => Part.Try(log, "the dynamic modifiers' entries", () =>
    {
        var add = Sig.Find(Signatures.AddToModifier);
        var constructor = Sig.Find(Signatures.ScopeConstructor);
        var country = Sig.Find(Signatures.ScopeSetCountry);
        var obj = Sig.Find(Signatures.ScopeSetObject);
        var integer = Sig.Find(Signatures.ScopeSetInt);
        var pair = Sig.Find(Signatures.ScopeSetPair);
        var empty = Sig.Find(Signatures.ModifierIsEmpty);
        var addModifier = Sig.Find(Signatures.ModifierAddModifier);
        var addSingle = Sig.Find(Signatures.ModifierAddSingle);
        var evaluate = Sig.Find(Signatures.ScriptedValue);
        var destructor = Sig.Find(Signatures.ScopeDestructor);
        Check(add, constructor, country, obj, integer, pair, empty, addModifier, evaluate, addSingle, destructor);
        _scopeConstructor = (delegate* unmanaged<nint, nint>)constructor;
        _scopeDestructor = (delegate* unmanaged<nint, void>)destructor;
        _setCountry = (delegate* unmanaged<nint, nint, byte, void>)country;
        _setObject = (delegate* unmanaged<nint, nint, byte, void>)obj;
        _setInt = (delegate* unmanaged<nint, int, byte, void>)integer;
        _setPair = (delegate* unmanaged<nint, long, byte, void>)pair;
        _isEmpty = (delegate* unmanaged<nint, byte>)empty;
        _addModifier = (delegate* unmanaged<nint, nint, long, int, nint, void>)addModifier;
        _addSingle = (delegate* unmanaged<nint, nint, long, void>)addSingle;
        _evaluate = (delegate* unmanaged<nint, nint, nint, nint, byte, nint>)evaluate;
        _definitions = Definitions(add);
        _hook = Patches.Hook<AddToFn>(add, AddTo);
    });

    /// <summary>
    /// Whether the game's function calls each helper where expected: the two scope constructors, the four setters,
    /// the empty check right before the adding of a modifier, the evaluation, the adding of a single pair, and the
    /// two destructors at its end. Throws when the game's code is not shaped that way.
    /// </summary>
    internal static void Check(nint add, nint constructor, nint country, nint obj, nint integer, nint pair, nint empty, nint addModifier,
        nint evaluate, nint addSingle, nint destructor)
    {
        Expect(add, ConstructorCall, constructor);
        Expect(add, SecondConstructorCall, constructor);
        Expect(add, SetCountryCall, country);
        Expect(add, SetObjectCall, obj);
        Expect(add, SetIntCall, integer);
        Expect(add, SetPairCall, pair);
        Expect(add, IsEmptyCall, empty);
        Expect(add, AddModifierCall, addModifier);
        Expect(add, EvaluateCall, evaluate);
        Expect(add, AddSingleCall, addSingle);
        Expect(add, DestructorCall, destructor);
        Expect(add, SecondDestructorCall, destructor);
        _ = Definitions(add);
    }

    private static void Expect(nint add, int at, nint target)
    {
        if (*(byte*)(add + at) != 0xE8 || add + at + 5 + *(int*)(add + at + 1) != target)
            throw new InvalidOperationException($"the game's AddToModifier does not call its helper at +{at:X}");
    }

    /// <summary>The slot holding the modifier definitions' database, read by the game's function (add rcx,[rip+disp]); throws when the read is not there.</summary>
    internal static nint Definitions(nint add)
    {
        var code = (byte*)(add + DefinitionsRead);
        if (code[0] != 0x48 || code[1] != 0x03 || code[2] != 0x0D) throw new InvalidOperationException("the game's AddToModifier does not read the modifier definitions' database where expected");
        return add + DefinitionsRead + 7 + *(int*)(code + 3);
    }

    private void AddTo(nint container, nint destination)
    {
        var definitions = _definitions != 0 ? *(nint*)_definitions : 0;
        if (container == 0 || destination == 0 || definitions == 0)
        {
            _hook!.OriginalFunction(container, destination);
            return;
        }
        *(byte*)(container + 0x40) = 0;
        var count = *(int*)(container + Count);
        if (count <= 0) return;
        var breakdown = *(int*)(destination + DestinationBreakdowns) > 0;
        var root = stackalloc byte[ScopeSize];
        new Span<byte>(root, ScopeSize).Clear();
        var current = stackalloc byte[ScopeSize];
        new Span<byte>(current, ScopeSize).Clear();
        var single = stackalloc byte[0x48];
        var pair = stackalloc ulong[2];
        _scopeConstructor((nint)root);
        Bind((nint)root, container);
        _scopeConstructor((nint)current);
        *(nint*)(current + ScopeParent) = (nint)root;
        var entries = *(nint*)(container + Entries);
        var modifier = destination + DestinationModifier;
        for (var i = 0; i < count; i++)
        {
            var entry = entries + i * EntrySize;
            var definition = *(nint*)(entry + EntryDefinition);
            var values = *(int*)(definition + DefinitionValueCount);
            if (breakdown && values > 0)
            {
                // One entry on its own: the game's own code makes its breakdown.
                new Span<byte>(single, 0x48).Clear();
                new ReadOnlySpan<byte>((void*)container, 0x28).CopyTo(new Span<byte>(single, 0x48));
                *(nint*)(single + 0x28) = entry;
                *(int*)(single + 0x30) = 1;
                *(int*)(single + 0x34) = 1;
                _hook!.OriginalFunction((nint)single, destination);
                continue;
            }
            var target = EntryTarget(entry);
            if (target == 0) _setCountry((nint)current, entry + EntryTag, 1);
            else if (target == 1) _setInt((nint)current, *(int*)(entry + EntryState), 1);
            else Bind((nint)current, container);

            var trigger = definition + DefinitionTrigger;
            if (*(int*)(trigger + 0x14) != 0)
            {
                var holds = (delegate* unmanaged<nint, nint, byte>)(*(nint*)*(nint*)trigger + 3 * sizeof(nint));
                if (holds(trigger, (nint)current) == 0)
                {
                    *(byte*)(entry + EntryEnabled) = 0;
                    if (values > 0) new Span<long>((void*)*(nint*)(entry + EntryCache), values).Clear();
                    continue;
                }
            }
            *(byte*)(entry + EntryEnabled) = 1;
            if (_isEmpty(definition + DefinitionModifier) == 0) _addModifier(modifier, definition + DefinitionModifierWrapper, 100000, -1, 0);
            if (breakdown || values <= 0) continue;
            var items = (byte*)*(nint*)(definition + DefinitionValues);
            var cache = *(long**)(entry + EntryCache);
            for (var j = 0; j < values; j++)
            {
                var item = items + j * ValueSize;
                long value = 0;
                _evaluate((nint)(item + 8), (nint)(&value), (nint)current, 0, 0);
                cache[j] = value;
                if (value == 0) continue;
                var id = *(uint*)item;
                if (*(int*)(definitions + id * DefinitionSize + DefinitionFlags) == 0) continue;
                pair[0] = id;
                pair[1] = (ulong)value;
                _addSingle(modifier, (nint)pair, 100000);
            }
        }
        _scopeDestructor((nint)current);
        _scopeDestructor((nint)root);
    }

    /// <summary>Binds the scope to what the container names: 0 its country (at +8, then +8 more), 1 an object (+0x10), 2 an int (+0x18), 3 two ints (+0x1C), 4 nothing.</summary>
    internal static int ContainerTarget(nint container)
    {
        if (*(nint*)(container + 0x08) != 0) return 0;
        if (*(nint*)(container + 0x10) != 0) return 1;
        if (*(int*)(container + 0x18) > 0) return 2;
        return *(int*)(container + 0x1C) != 0 || *(int*)(container + 0x20) != 0 ? 3 : 4;
    }

    /// <summary>What an entry names for its own scope: 0 its country (at +8), 1 an int (+0xC), 2 the container's own target.</summary>
    internal static int EntryTarget(nint entry) => *(int*)(entry + EntryTag) > 0 ? 0 : *(int*)(entry + EntryState) > 0 ? 1 : 2;

    private void Bind(nint scope, nint container)
    {
        switch (ContainerTarget(container))
        {
            case 0: _setCountry(scope, *(nint*)(container + 0x08) + 8, 1); break;
            case 1: _setObject(scope, *(nint*)(container + 0x10), 1); break;
            case 2: _setInt(scope, *(int*)(container + 0x18), 1); break;
            case 3: _setPair(scope, *(long*)(container + 0x1C), 1); break;
        }
    }
}
