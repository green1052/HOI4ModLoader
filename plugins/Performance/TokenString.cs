using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The lexer's token strings are one table of 32-byte entries that the game reads under a lock. The table's grower
/// is wrapped in a version counter here, so that a read which sees an even counter (nobody growing) and no writer
/// on the lock takes its entry without the lock; any other read is the game's own. Before the table is set up the
/// game is asked, and an index past the last is the empty string.
/// </summary>
internal sealed unsafe class TokenString
{
    [Function(CallingConventions.Microsoft)] internal delegate nint GetFn(int index);
    [Function(CallingConventions.Microsoft)] internal delegate void GrowFn(nint context);
    internal delegate nint OriginalFn(int index);

    private static nint _initialised, _most, _empty, _book, _table;
    private static long _version;

    /// <summary>Installs the reads: the grower is hooked first, so that a read never misses a growth.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the lexer's token strings", () =>
        {
            var code = (byte*)Sig.Find(Signatures.TokenString);
            _initialised = Data(code, 0x09, [0x80, 0x3D], 1); // cmp byte ptr [rip+disp32], imm8: the address is after the immediate
            _most = Data(code, 0x17, [0x3B, 0x1D]);
            _empty = Data(code, 0x76, [0x48, 0x8D, 0x05]);
            _book = Data(code, 0x83, [0x48, 0x8D, 0x0D]);
            _table = Data(code, 0x93, [0x48, 0x03, 0x1D]);
            _grow = Patches.Hook<GrowFn>(Sig.Find(Signatures.TokenTableGrow), context =>
            {
                Interlocked.Increment(ref _version);
                try { _grow!.OriginalFunction(context); }
                finally { Interlocked.Increment(ref _version); }
            });
            _get = Patches.Hook<GetFn>((nint)code, index => Read(index, _initialised, _most, _empty, _book, _table, ref _version, i => _get!.OriginalFunction(i)));
        });
    }

    private static IHook<GetFn>? _get;
    private static IHook<GrowFn>? _grow;

    /// <summary>
    /// The data address a <c>rip-relative</c> instruction at <paramref name="at"/> of the code refers to, once its first
    /// bytes are <paramref name="expect"/>; <paramref name="tail"/> is how many bytes follow its displacement.
    /// </summary>
    private static nint Data(byte* code, int at, byte[] expect, int tail = 0)
    {
        for (var i = 0; i < expect.Length; i++)
            if (code[at + i] != expect[i]) throw new InvalidOperationException($"the token string's read does not refer to its data at +{at:X}");
        return (nint)(code + at) + expect.Length + 4 + tail + *(int*)(code + at + expect.Length);
    }

    /// <summary>
    /// The string of token number <paramref name="index"/>: the game's while the table is not set up; the empty
    /// string past the last; from the table without the lock while the version is even and the lock has no writer;
    /// the game's otherwise.
    /// </summary>
    internal static nint Read(int index, nint initialised, nint most, nint empty, nint book, nint table, ref long version, OriginalFn original)
    {
        if (*(byte*)initialised == 0) return original(index);
        if (index > *(int*)most) return empty;
        ref var writers = ref *(int*)(book + 4);
        var seen = Volatile.Read(ref version);
        if ((seen & 1) == 0 && Volatile.Read(ref writers) == 0)
        {
            var entries = *(nint*)table;
            if (Volatile.Read(ref version) == seen && Volatile.Read(ref writers) == 0) return entries + (nint)((long)index << 5);
        }
        return original(index);
    }
}
