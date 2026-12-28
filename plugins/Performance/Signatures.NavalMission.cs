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

    /// <summary>
    /// A task force's modifier value, where the second modifier is looked up after the first was read: mov rbx,rax; lea
    /// rdx,[rsp+78h]; mov rcx,rbp; call, then the first multiplied with it over 100000 and added (add [rsi],rdx).
    /// </summary>
    [Signature] public const string TaskForceModifier =
        "48 8B D8 48 8D 54 24 78 48 8B CD E8 ?? ?? ?? ?? 48 8B 0B 48 0F AF 08 48 B8 09 E1 D1 C6 11 6B F1 29 48 F7 E9 48 C1 FA 0E 48 8B C2 48 C1 E8 3F 48 03 D0 48 01 16";
}
