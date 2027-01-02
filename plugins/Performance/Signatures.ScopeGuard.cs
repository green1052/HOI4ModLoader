using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the thread's temporary variable map and its guard (TempVariableMap, TriggerGuard, ScopeGuard) ----

    /// <summary>
    /// CThreadData::AcquireTempVarMap() -> whether taken: not when the thread's context has one already (its +0x28);
    /// the context's map (its +0x30) is cleared when it holds anything, and the flag set.
    /// </summary>
    [Signature] public const string AcquireTempVarMap =
        "48 89 5C 24 08 57 48 83 EC 20 8B 0D ?? ?? ?? ?? 65 48 8B 04 25 58 00 00 00 BF 28 00 00 00 48 8B 1C C8 80 3C 1F 00 75 2E B8 E8 20 00 00";

    /// <summary>
    /// The temporary variable map's guard, made (guard, scope, whether an effect) -> guard: zeroes the guard, takes the
    /// thread's temporary map (+0x28 of the context, kept in the guard's first byte) and, when taken, keeps the
    /// scope's variable map in the guard.
    /// </summary>
    [Signature] public const string ScopeGuardConstructor =
        "40 53 55 56 57 48 83 EC 48 41 0F B6 D8 C6 01 00 33 FF 88 59 01 48 89 79 08 48 8B EA 48 89 79 10 48 8B F1 E8 ?? ?? ?? ?? 88 06";

    /// <summary>
    /// The temporary variable map's guard, dropped (guard): nothing when it took no map; the map released (the
    /// context's +0x28 cleared) when it is not an effect's or has no scope map; else the scope's map told and released.
    /// </summary>
    [Signature] public const string ScopeGuardDestructor =
        "40 53 48 83 EC 40 48 8B D9 80 39 00 0F 84 ?? ?? ?? ?? 80 3D ?? ?? ?? ?? 00 74 5F 80 3D ?? ?? ?? ?? 00 75 56";
}
