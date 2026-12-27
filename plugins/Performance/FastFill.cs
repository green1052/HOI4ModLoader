using HOI4ModLoader;

namespace Performance;

/// <summary>
/// Three fills the game does a word at a time in its supply check of naval bases without a sea province (0xFFFF
/// words, two per byte count) are done a byte at a time with one <c>rep stosb</c>, which recent Intel and AMD CPUs
/// run from their fast-string engine: the same bytes are written.
/// </summary>
internal sealed unsafe class FastFill
{
    /// <summary>Installs the fills, each over the game's expected bytes.</summary>
    internal void Install(Logger log)
    {
        Part.Try(log, "the supply's first fill", () => Patches.Bytes(Sig.Find(Signatures.FillWordR15), "49 0F BF C7 66 F3 AB", "B0 FF 48 01 C9 F3 AA"));
        Part.Try(log, "the supply's second fill", () => Patches.Bytes(Sig.Find(Signatures.FillWordR14), "49 0F BF C6 66 F3 AB", "B0 FF 48 01 C9 F3 AA"));
        Part.Try(log, "the supply's third fill", () => Patches.Bytes(Sig.Find(Signatures.FillWordR14KeepRdi), "49 0F BF C6 49 8B FD 66 F3 AB", "49 8B FD B0 FF 48 01 C9 F3 AA"));
    }
}
