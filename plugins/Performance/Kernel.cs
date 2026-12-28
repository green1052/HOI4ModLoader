using System.Runtime.InteropServices;

namespace Performance;

/// <summary>The Windows calls the features need that the runtime has no wrapper for.</summary>
internal static unsafe partial class Kernel
{
    /// <summary>SYSTEM_INFO: only dwNumberOfProcessors is read.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    internal struct SystemInfo { [FieldOffset(32)] internal uint Processors; }

    /// <summary>GROUP_AFFINITY.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GroupAffinity { internal nuint Mask; internal ushort Group; }

    private const uint Reserve = 0x2000, Commit = 0x1000, ReadWrite = 4, ExecuteRead = 0x20, AboveNormalPriorityClass = 0x8000;

    [LibraryImport("kernel32.dll")] internal static partial void GetSystemInfo(out SystemInfo system);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool SwitchToThread();
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool GetLogicalProcessorInformationEx(int relationship, nint buffer, ref uint length);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool GetProcessAffinityMask(nint process, out nuint processMask, out nuint systemMask);
    [LibraryImport("kernel32.dll", SetLastError = true)] internal static partial nuint SetThreadAffinityMask(nint thread, nuint mask);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool GetThreadGroupAffinity(nint thread, out GroupAffinity affinity);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool SetThreadGroupAffinity(nint thread, in GroupAffinity affinity, nint previous);
    [LibraryImport("kernel32.dll")] internal static partial uint GetActiveProcessorCount(ushort group);
    [LibraryImport("kernel32.dll")] internal static partial uint GetThreadId(nint thread);
    [LibraryImport("kernel32.dll")] internal static partial uint GetCurrentThreadId();
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool SetPriorityClass(nint process, uint priorityClass);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool SetProcessInformation(nint process, int informationClass, in PowerThrottlingState state, uint size);
    [LibraryImport("kernel32.dll", SetLastError = true)] internal static partial nint VirtualAlloc(nint address, nuint size, uint allocationType, uint protect);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool VirtualProtect(nint address, nuint size, uint newProtect, out uint oldProtect);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool FlushInstructionCache(nint process, nint address, nuint size);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool QueryPerformanceCounter(out long counter);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool QueryPerformanceFrequency(out long frequency);
    [LibraryImport("kernel32.dll")] internal static partial uint GetTickCount();
    [LibraryImport("kernel32.dll")] internal static partial ulong GetTickCount64();
    [LibraryImport("kernel32.dll")] internal static partial void Sleep(uint milliseconds);
[LibraryImport("kernel32.dll")] internal static partial void ExitProcess(uint code);
    [LibraryImport("user32.dll")] internal static partial uint GetQueueStatus(uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool GetLastInputInfo(ref LastInputInfo info);
    [LibraryImport("user32.dll")] internal static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] internal static partial uint GetWindowThreadProcessId(nint window, out uint processId);
    [LibraryImport("kernel32.dll", SetLastError = true)] internal static partial nint CreateFileMappingW(nint file, nint attributes, uint protect, uint high, uint low, nint name);
    [LibraryImport("kernel32.dll", SetLastError = true)] internal static partial nint MapViewOfFile(nint mapping, uint access, uint high, uint low, nuint size);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool UnmapViewOfFile(nint view);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll")] internal static partial nuint VirtualQuery(nint address, out MemoryBasicInformation info, nuint length);
    [LibraryImport("ntdll.dll")] internal static partial int RtlAddGrowableFunctionTable(out nint table, nint functions, uint count, uint maximum, nint start, nint end);
    [LibraryImport("ntdll.dll")] internal static partial int RtlGrowFunctionTable(nint table, uint count);

    /// <summary>MEMORY_BASIC_INFORMATION: a page range's state (8192: committed) and protection (0x20: execute and read).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    internal struct MemoryBasicInformation
    {
        [FieldOffset(24)] internal nuint Size;
        [FieldOffset(32)] internal uint State;
        [FieldOffset(36)] internal uint Protect;
    }

    /// <summary>LASTINPUTINFO: its size and the tick count of the last input.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct LastInputInfo { internal uint Size, Time; }

    /// <summary>PROCESS_POWER_THROTTLING_STATE: ControlMask bits say which StateMask bits to set (1: execution speed, 4: timer resolution).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PowerThrottlingState { internal uint Version, ControlMask, StateMask; }

    /// <summary>PROCESSOR_POWER_THROTTLING_CURRENT_POLICY.</summary>
    private const int ProcessPowerThrottling = 4;

    // kernel32's CPU set functions, looked up by name: Windows before 10 has none.
    private static readonly nint ReadCpuSets = Export("GetSystemCpuSetInformation"), ChooseCpuSets = Export("SetThreadSelectedCpuSets");

    private static nint Export(string name) =>
        NativeLibrary.TryLoad("kernel32.dll", out var kernel) && NativeLibrary.TryGetExport(kernel, name, out var address) ? address : 0;

    /// <summary>Whether the thread's CPU sets can be chosen on this Windows.</summary>
    internal static bool HasCpuSets => ChooseCpuSets != 0;

    /// <summary>
    /// Every CPU set of the process (SYSTEM_CPU_SET_INFORMATION records), or null when the function is missing or fails.
    /// A record: Size (0), Type (4), then Id (8, DWORD), Group (12, WORD), the logical processor (14), the core (15), the
    /// last level cache (16), the NUMA node (17), the efficiency class (18).
    /// </summary>
    internal static byte[]? CpuSets()
    {
        if (ReadCpuSets == 0) return null;
        var read = (delegate* unmanaged<nint, uint, uint*, nint, uint, bool>)ReadCpuSets;
        uint size = 0;
        if (read(0, 0, &size, -1, 0) || size == 0) return null;
        var buffer = new byte[size];
        fixed (byte* first = buffer)
            return read((nint)first, size, &size, -1, 0) ? buffer : null;
    }

    /// <summary>The CPU sets a thread may run on, by id. False when the function is missing or refuses.</summary>
    internal static bool SelectCpuSets(nint thread, uint[] sets)
    {
        if (ChooseCpuSets == 0 || sets.Length == 0) return false;
        var choose = (delegate* unmanaged<nint, uint*, uint, bool>)ChooseCpuSets;
        fixed (uint* first = sets) return choose(thread, first, (uint)sets.Length);
    }

    /// <summary>Makes executable memory of <paramref name="bytes"/>: where it was written first, then read and execute.</summary>
    internal static nint Executable(ReadOnlySpan<byte> bytes)
    {
        var code = VirtualAlloc(0, (nuint)((bytes.Length + 15) & ~15), Commit | Reserve, ReadWrite);
        if (code == 0) return 0;
        bytes.CopyTo(new Span<byte>((void*)code, bytes.Length));
        if (!VirtualProtect(code, (nuint)bytes.Length, ExecuteRead, out _)) return 0;
        _ = FlushInstructionCache(-1, code, (nuint)bytes.Length);
        return code;
    }

    /// <summary>Unthrottles the process' execution speed and timer resolution, as far as Windows allows.</summary>
    internal static bool Untrottle(uint controlMask)
    {
        var state = new PowerThrottlingState { Version = 1, ControlMask = controlMask, StateMask = 0 };
        return SetProcessInformation(-1, ProcessPowerThrottling, state, (uint)sizeof(PowerThrottlingState));
    }

    /// <summary>Raises the process' priority class a little: above normal.</summary>
    internal static bool RaisePriority() => SetPriorityClass(-1, AboveNormalPriorityClass);
}
