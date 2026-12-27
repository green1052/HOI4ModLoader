using System.Runtime.CompilerServices;

namespace Performance;

/// <summary>
/// Three instructions the runtime has no intrinsic for, written once to executable memory: the time stamp counter
/// (the clock of every timed wait), and the pair that waits for a write to memory (umonitor, umwait).
/// </summary>
internal static unsafe class Instructions
{
    private static readonly nint Clock = Kernel.Executable([0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0xC3]); // rdtsc; shl rdx,32; or rax,rdx; ret
    private static readonly nint Monitor = Kernel.Executable([0xF3, 0x0F, 0xAE, 0xF1, 0xC3]);                             // umonitor rcx; ret
    private static readonly nint Wait = Kernel.Executable([0xF2, 0x48, 0x0F, 0xAE, 0xF1, 0xC3]);                           // umwait ecx,rdx; ret

    /// <summary>Whether the time stamp counter can be read.</summary>
    internal static bool HasClock => Clock != 0;

    /// <summary>Whether umonitor and umwait can be used.</summary>
    internal static bool HasWait => Monitor != 0 && Wait != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Now() => ((delegate* unmanaged[SuppressGCTransition]<ulong>)Clock)();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Watch(nint address) => ((delegate* unmanaged[SuppressGCTransition]<nint, void>)Monitor)(address);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Sleep(uint control, ulong deadline) => ((delegate* unmanaged<uint, ulong, void>)Wait)(control, deadline);
}
