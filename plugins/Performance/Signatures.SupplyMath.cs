using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the supply series and the motorization (SupplyMath): two leaves of the hourly supply update ----

    /// <summary>
    /// CSupplyScore::Series(out, amount) -> out: the sum of a falling rate over the amount in steps of 100000. A
    /// negative amount takes a global's value; then the step and the rate are two more globals (mov r10,[..]; mov
    /// r8,[..]), and the loop divides by the magic of 100000.
    /// </summary>
    [Signature] public const string SupplySeries =
        "48 83 EC 08 4C 8B CA 4C 8B D9 48 85 D2 79 17 48 8B 05 ?? ?? ?? ?? 48 85 C0 7E 0B 48 89 01 48 8B C1 48 83 C4 08 C3 4C 8B 15 ?? ?? ?? ?? B9 40 42 0F 00 4C 8B 05 ?? ?? ?? ?? 4D 85 D2 75 04 8B C1 EB 26";

    /// <summary>
    /// GetSupplyMotorizationFactor(modes, out, tag, default mode) -> out: a country's index from the tag (the call
    /// when the tag is not 0), looked for in the list of (country, mode) pairs twice one by one; the mode byte then
    /// scales a global: 0, half of it, or all of it, over the magic of 100000.
    /// </summary>
    [Signature] public const string SupplyMotorization =
        "48 89 5C 24 10 44 89 44 24 18 56 57 41 56 48 83 EC 30 33 DB 41 0F B6 F9 4C 8B F2 48 8B F1 45 85 C0 75 04 8B C3 EB 0A 48 8D 4C 24 60 E8 ?? ?? ?? ?? 48 8B 16 48 63 4E 0C 4C 8B C2 4C 8D 0C CA 49 3B D1 74 26 41 39 00 74 0B 49 83 C0 08 4D 3B C1 75 F2 EB 16 39 02 74 0E 48 83 C2 08 49 3B D1 75 F3 40 32 FF EB 04 0F B6 7A 04 40 0F B6 CF 40 84 FF 74 6B 83 E9 01 74 61 83 F9 01 74 55";

    /// <summary>
    /// CSupplyScore::Evaluate(score, out, context, bonus) -> out: the score's hub nodes' values (the entries at 0x60,
    /// the count at 0x6C) summed, halved for type 1 and whole for type 2, through the series twice (the sum, and
    /// 100000); less the days since the score's day (the int at 0x94) times a global, plus the bonus, at least 0, times
    /// the score's part (0x48) of its total. The match is the function's first bytes.
    /// </summary>
    [Signature] public const string SupplyScore =
        "40 53 55 56 57 41 56 48 83 EC 20 48 63 41 6C 33 FF 49 8B D9 89 7C 24 50 4C 8B 49 60 4C 8B F2 48 8B F1 44 8B D7 48 BD 09 E1 D1 C6 11 6B F1 29";
}
