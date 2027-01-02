using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The thread's temporary variable map taken: when the thread's context has one already, nothing is taken; when its
/// map was never made, the game's own function makes it; else the map is cleared through the clear (the map's own
/// hook when that is on) when it holds anything, opened for the writes to note where they insert, and the context's
/// flag set. The game's own function does the same with its assert paths and a call into the clear for an empty map too.
/// </summary>
internal sealed unsafe class TempVariableMap
{
    [Function(CallingConventions.Microsoft)] internal delegate byte AcquireFn();

    // The thread's context: the flag of a map taken (+0x28), the flag of a map made (+0x20E8), the map itself (+0x30).
    private const int Taken = 0x28, Made = 0x20E8, Map = 0x30;

    private IHook<AcquireFn>? _hook;
    /// <summary>The slot with the index of the game's thread storage, read from the game's own function.</summary>
    internal static nint TlsIndex;
    /// <summary>The variable map's clear: through its hook when that is on.</summary>
    internal static delegate* unmanaged<nint, void> Clear;

    internal void Install(Logger log) => Part.Try(log, "the thread's temporary variable map", () =>
    {
        var at = Sig.Find(Signatures.AcquireTempVarMap);
        Read(at);
        Clear = (delegate* unmanaged<nint, void>)Sig.Find(Signatures.VarMapClear);
        _hook = Patches.Hook<AcquireFn>(at, Acquire);
    });

    /// <summary>The slot of the thread storage from the function's own load: throws when the game's code is not shaped that way.</summary>
    internal static void Read(nint at)
    {
        var code = (byte*)at;
        if (code[0xA] != 0x8B || code[0xB] != 0x0D) throw new InvalidOperationException("the game's AcquireTempVarMap does not load its thread storage's slot where it did");
        TlsIndex = at + 0x10 + *(int*)(at + 0xC);
    }

    /// <summary>The thread's storage of the game's local variables, or 0 without the slot.</summary>
    internal static nint Storage() => TlsIndex != 0 ? (*(nint**)(Instructions.ThreadBlock() + 0x58))[(uint)*(nint*)TlsIndex] : 0;

    private byte Acquire() => TryTake(Storage(), out var taken) ? taken : _hook!.OriginalFunction();

    /// <summary>
    /// Takes the thread's temporary variable map for <paramref name="storage"/> (the thread's context): false when the
    /// game's own function has to say (the map was never made). A map already taken is not taken again; one holding
    /// anything is cleared first.
    /// </summary>
    internal static bool TryTake(nint storage, out byte taken)
    {
        taken = 0;
        if (*(byte*)(storage + Taken) != 0) return true;
        if (*(byte*)(storage + Made) == 0) return false;
        var vmap = storage + Map;
        if (*(int*)(vmap + VarMap.MapAt + 0x10) > 0) Clear(vmap);
        // The map as taken: what is inserted into it from now on is noted, at most 64 places.
        var map = vmap + VarMap.MapAt;
        VarMap.Temp = new VarMap.TempVars { Map = vmap };
        VarMap.Temp.Reset(*(nint*)(map + 8), *(int*)(map + 0x14), *(byte*)(map + 0x18));
        *(byte*)(storage + Taken) = 1;
        taken = 1;
        return true;
    }
}
