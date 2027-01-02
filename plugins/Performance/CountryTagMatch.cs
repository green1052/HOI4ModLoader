using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A target's entry for a country is looked for in a list of entries of 0x220 bytes (the list at +0x4A8, the count at
/// +0x4B4): each entry's tag is resolved and compared with the wanted tag, or the two countries' indices when both
/// tags are not 0. The game makes a scope for every entry before it knows whether one is read; here a scope is made
/// only where it is read (a dynamic tag evaluated, a tag resolved through its variable), a tag without a variable is
/// resolved without one, and the next entry's tag is asked for ahead.
/// </summary>
internal sealed unsafe class CountryTagMatch
{
    [Function(CallingConventions.Microsoft)] internal delegate nint FindFn(nint self, nint query);
    [Function(CallingConventions.Microsoft)] internal delegate nint ScopeCtorFn(nint scope);
    [Function(CallingConventions.Microsoft)] internal delegate void ScopeDtorFn(nint scope);
    [Function(CallingConventions.Microsoft)] internal delegate nint ResolveFn(nint tag, uint* result, nint scope, byte flag);
    [Function(CallingConventions.Microsoft)] internal delegate uint TagIndexFn(uint* tag);

    /// <summary>The game's five calls the match makes: the scope's constructor and destructor, the tag's evaluation and resolution, the tag's index.</summary>
    internal readonly record struct Callees(ScopeCtorFn Ctor, ScopeDtorFn Dtor, ResolveFn Evaluate, ResolveFn Resolve, TagIndexFn Index);

    private IHook<FindFn>? _find;
    private Callees _game;

    internal void Install(Logger log) =>
        Part.Try(log, "the target entry's country tag match", () =>
        {
            var at = Sig.Find(Signatures.CountryTagMatch);
            _game = new Callees(Callee<ScopeCtorFn>(at, 0x4F), Callee<ScopeDtorFn>(at, 0xDB), Callee<ResolveFn>(at, 0x84), Callee<ResolveFn>(at, 0xA0), Callee<TagIndexFn>(at, 0xC4));
            _find = Patches.Hook<FindFn>(at, OnFind);
        });

    /// <summary>The game function the direct call (E8 rel32) at <paramref name="offset"/> of the match at <paramref name="at"/> goes to.</summary>
    private static T Callee<T>(nint at, int offset) where T : Delegate
    {
        var code = (byte*)at + offset;
        if (code[0] != 0xE8) throw new InvalidOperationException($"no call at +{offset:X}");
        return Patches.Function<T>((nint)(code + 5 + *(int*)(code + 1)));
    }

    private nint OnFind(nint self, nint query) => (nint)Find((byte*)self, *(uint*)query, *(uint*)(query + 4), _game);

    /// <summary>
    /// The first entry whose resolved tag is <paramref name="tag"/>, or whose country's index is <paramref name="index"/>
    /// while both tags are not 0; null when the list is empty or none matches. Each entry: the tag id at +0x198, its
    /// variable at +0x1A0, the dynamic tag's object at +0xC8 with its kind (a word) at +0xD0.
    /// </summary>
    internal static byte* Find(byte* self, uint tag, uint index, Callees game)
    {
        var count = *(int*)(self + 0x4B4);
        if (count <= 0) return null;
        var scope = stackalloc long[0x18]; // 0xC0 bytes, 8-aligned: the game's own scope object
        for (var i = 0; i < count; i++)
        {
            var entry = *(byte**)(self + 0x4A8) + 0x220L * i;
            Sse.Prefetch0(entry + 0x220 + 0x198);
            var id = *(int*)(entry + 0x198);
            var variable = *(nint*)(entry + 0x1A0);
            uint resolved = 0;
            if (!(id > 0 || variable != 0) && *(int*)(entry + 0xD0) != 0)
            {
                var made = game.Ctor((nint)scope);
                game.Evaluate((nint)(entry + 0xC8), &resolved, made, 0);
                game.Dtor(made);
            }
            else if (variable == 0) game.Resolve((nint)(entry + 0x198), &resolved, 0, 0); // a static tag: the game's resolution reads no scope
            else
            {
                var made = game.Ctor((nint)scope);
                game.Resolve((nint)(entry + 0x198), &resolved, made, 0);
                game.Dtor(made);
            }
            var match = tag == resolved;
            if (!match && tag != 0 && resolved != 0) match = index == game.Index(&resolved);
            if (match) return entry;
        }
        return null;
    }
}
