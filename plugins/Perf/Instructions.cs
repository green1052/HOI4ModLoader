using System.Runtime.CompilerServices;

namespace Performance;

/// <summary>
/// Four instructions the runtime has no intrinsic for, written once to executable memory: the time stamp counter
/// (the clock of every timed wait), the pair that waits for a write to memory (umonitor, umwait), and the thread's
/// own thread environment block.
/// </summary>
internal static unsafe class Instructions
{
    private static readonly nint Clock = Kernel.Executable([0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0xC3]); // rdtsc; shl rdx,32; or rax,rdx; ret
    private static readonly nint Monitor = Kernel.Executable([0xF3, 0x0F, 0xAE, 0xF1, 0xC3]);                             // umonitor rcx; ret
    private static readonly nint Wait = Kernel.Executable([0xF2, 0x48, 0x0F, 0xAE, 0xF1, 0xC3]);                           // umwait ecx,rdx; ret
    private static readonly nint Thread = Kernel.Executable([0x65, 0x48, 0x8B, 0x04, 0x25, 0x30, 0x00, 0x00, 0x00, 0xC3]);  // mov rax,gs:[30h]; ret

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

    /// <summary>The calling thread's thread environment block: its stack's bounds (at +8 and +0x10) and its local storage slots (+0x58).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static nint ThreadBlock() => ((delegate* unmanaged[SuppressGCTransition]<nint>)Thread)();
}
