using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the naval missions' hourly update (NavalSpotting, TaskForceWeather) ----

    /// <summary>
    /// CNavalMission's hourly update, where its spotting begins: mov rbx,[rsi+8]; xor r8d,r8d; lea rdx,[rbp-79h]; mov
    /// rcx,rsi; call, then the task force's modifier 0x2A asked for, whose answer has 100000 (186A0h) added to it.
    /// </summary>
    [Signature] public const string NavalSpotting =
        "48 8B 5E 08 45 33 C0 48 8D 55 87 48 8B CE E8 ?? ?? ?? ?? 44 88 64 24 28 4C 89 64 24 20 45 33 C9 41 B8 2A 00 00 00 48 8B D3 48 8D 4D 67 E8 ?? ?? ?? ?? 48 8B 08 48 81 C1 A0 86 01 00";
}
