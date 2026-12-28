using HOI4ModLoader;

namespace Performance;

/// <summary>
/// A worker thread of the game's task pool starts with the control bits of its FPU state (MXCSR) set to
/// round to nearest with every exception masked. The thread's entry is where that is made sure of, so a
/// worker inherits nothing else from whichever thread created it. The thread must not start in managed
/// code, so the entry's first instruction is replaced by a short piece of assembly that stores the register,
/// sets the bits and loads it back, then goes on with the game's code.
/// </summary>
internal static unsafe class WorkerFpu
{
    private const uint Control = 0xFFC0, Canonical = 0x1F80;

    /// <summary>Installs the guard over the worker entry's first instruction (mov [rsp+18h],rbx).</summary>
    internal static void Install(Logger log)
    {
        Part.Try(log, "the workers' FPU state", () => Patches.Asm(Sig.Find(Signatures.WorkerEntry), 5,
            "use64", "mov [rsp+18h], rbx", "sub rsp, 8", "stmxcsr [rsp]", $"and dword [rsp], 0x{~Control:X8}", $"or dword [rsp], 0x{Canonical:X4}", "ldmxcsr [rsp]", "add rsp, 8"));
    }

    /// <summary>The register with its control bits (the mask, the rounding and the flush-to-zero bits) as the workers are to have them; the status flags stay.</summary>
    internal static uint Canonicalised(uint mxcsr) => (mxcsr & ~Control) | Canonical;

    /// <summary>Whether the register's control bits are not as they are to be.</summary>
    internal static bool Needs(uint mxcsr) => (mxcsr & Control) != Canonical;
}
