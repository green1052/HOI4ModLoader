using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace Performance;

/// <summary>The stack a generated function makes for itself, which tells the system how to unwind through it.</summary>
internal enum Frame { Leaf, Trigger, Formula }

/// <summary>
/// Executable memory for generated code, never writable and executable through one address (W^X): each slab is one
/// page-file mapping seen twice, through a writable view code is written with, and through a read-and-execute view
/// that is called. Each function is entered with unwind information, so an exception can pass through it.
/// </summary>
internal static unsafe class JitCode
{
    private const int MostSlabs = 12, MostFunctions = 16384, EntryBytes = 12; // a RUNTIME_FUNCTION: begin, end, unwind info, relative to the executable view
    private const nuint SlabBytes = 4 << 20, Head = 48, Align = 31;           // the unwind information of the three frames, then the functions, each at 32 bytes
    private const uint Committed = 0x1000, ExecuteReadWrite = 0x40, MapWrite = 2, MapReadExecute = 0x24;
    private const nint NoFile = -1;

    private static readonly Lock Gate = new();
    private static readonly List<Slab> Slabs = [];
    private static Slab? _current;

    private sealed class Slab
    {
        internal nint Writable, Executable, Table, Functions;
        internal nuint Size, Used = Head;
        internal uint Count;
    }

    /// <summary>
    /// The unwind information of <paramref name="frame"/>: version 1, the codes of a prologue in falling offset order
    /// (2 allocates the stack, 0 pushes a register), written into the slab's writable view before its first function.
    /// </summary>
    private static ReadOnlySpan<byte> Unwind(Frame frame) => frame switch
    {
        Frame.Trigger => [1, 11, 4, 0, 0x0B, 0x32, 0x06, 0x70, 0x05, 0x60, 0x04, 0x30],                            // endbr64; push rbx, rsi, rdi; sub rsp,20
        Frame.Formula => [1, 15, 6, 0, 0x0F, 0x92, 0x08, 0x80, 0x07, 0x70, 0x06, 0x60, 0x05, 0x50, 0x04, 0x40], // endbr64; push rbx, rbp, rsi, rdi, r12; sub rsp,50
        _ => [1, 0, 0, 0],                                                                                          // no prologue: a leaf
    };

    private static Slab? New(nuint least)
    {
        if (Slabs.Count >= MostSlabs || least > nuint.MaxValue - 0xFFFF) return null;
        var size = Math.Max(SlabBytes, (least + 0xFFFF) & ~(nuint)0xFFFF);
        var mapping = Kernel.CreateFileMappingW(NoFile, 0, ExecuteReadWrite, (uint)(size >> 32), (uint)size, 0);
        if (mapping == 0) return null;
        var writable = Kernel.MapViewOfFile(mapping, MapWrite, 0, 0, size);
        var executable = writable == 0 ? 0 : Kernel.MapViewOfFile(mapping, MapReadExecute, 0, 0, size);
        Kernel.CloseHandle(mapping); // the views keep it alive
        if (executable == 0)
        {
            if (writable != 0) Kernel.UnmapViewOfFile(writable);
            return null;
        }
        var slab = new Slab { Writable = writable, Executable = executable, Size = size };
        foreach (var frame in new[] { Frame.Trigger, Frame.Formula, Frame.Leaf })
            Unwind(frame).CopyTo(new Span<byte>((void*)(writable + (nint)UnwindAt(frame)), 16));
        slab.Functions = (nint)NativeMemory.AllocZeroed((nuint)(MostFunctions * EntryBytes));
        if (Kernel.RtlAddGrowableFunctionTable(out slab.Table, slab.Functions, 0, MostFunctions, executable, executable + (nint)size) < 0)
            slab.Table = 0; // no table: the code runs, only unwinding through it is not described
        Slabs.Add(slab);
        return slab;
    }

    /// <summary>Where the unwind information of <paramref name="frame"/> lies in a slab.</summary>
    private static nuint UnwindAt(Frame frame) => frame == Frame.Trigger ? (nuint)0 : frame == Frame.Formula ? (nuint)16 : 32;

    /// <summary>
    /// Puts <paramref name="code"/>, which begins with the prologue of <paramref name="frame"/>, into executable memory:
    /// the address to call. 0 when the executable memory is used up.
    /// </summary>
    internal static nint Commit(ReadOnlySpan<byte> code, Frame frame)
    {
        lock (Gate)
        {
            var at = _current == null ? 0 : (_current.Used + Align) & ~(nuint)Align;
            if (_current == null || at > _current.Size - (nuint)code.Length || _current.Count >= MostFunctions && _current.Table != 0)
            {
                _current = New((nuint)code.Length + 128);
                if (_current == null) return 0;
                at = (_current.Used + Align) & ~(nuint)Align;
            }
            code.CopyTo(new Span<byte>((void*)(_current.Writable + (nint)at), code.Length));
            _current.Used = at + (nuint)code.Length;
            Kernel.FlushInstructionCache(-1, _current.Executable + (nint)at, (nuint)code.Length);
            if (_current.Table != 0 && _current.Count < MostFunctions)
            {
                var entry = (uint*)(_current.Functions + (nint)(_current.Count * EntryBytes));
                *entry++ = (uint)at;
                *entry++ = (uint)(at + (nuint)code.Length);
                *entry = (uint)UnwindAt(frame);
                Kernel.RtlGrowFunctionTable(_current.Table, ++_current.Count);
            }
            return _current.Executable + (nint)at;
        }
    }

    /// <summary>Whether <paramref name="address"/> lies in memory this class made: committed, execute and read only.</summary>
    internal static bool IsExecuteRead(nint address)
    {
        if (Kernel.VirtualQuery(address, out var info, (nuint)sizeof(Kernel.MemoryBasicInformation)) == 0) return false;
        return info.State == Committed && info.Protect == 0x20;
    }
}

/// <summary>The registers generated code works with.</summary>
internal enum Reg : byte { Rax = 0, Rcx = 1, Rdx = 2, Rbx = 3, Rbp = 5, Rsi = 6, Rdi = 7, R8 = 8, R12 = 12 }

/// <summary>The conditions generated code branches on.</summary>
internal enum Cc : byte { Equal = 0x84, NotEqual = 0x85, AboveEqual = 0x83, Greater = 0x8F, LessEqual = 0x8E }

/// <summary>
/// x64 machine code under construction: bytes and jumps to labels, resolved when the code is finished. It has what
/// the generated code needs, nothing more.
/// </summary>
internal sealed class X64Writer
{
    // Intel's Skylake to Comet Lake jump over a 32-byte line: a jump is moved off the line's end (a speed matter only).
    private static readonly bool PadJumps = NeedsJumpPad();

    private readonly List<byte> _bytes = [];
    private readonly List<int> _labels = [];
    private readonly List<(int At, int Label)> _jumps = [];

    /// <summary>The place in the code a label is bound, or a jump is written: to come back to when what follows cannot be generated.</summary>
    internal readonly record struct Spot(int Bytes, int Labels, int Jumps);

    internal Spot Mark() => new(_bytes.Count, _labels.Count, _jumps.Count);

    internal void Rollback(Spot spot)
    {
        _bytes.RemoveRange(spot.Bytes, _bytes.Count - spot.Bytes);
        _labels.RemoveRange(spot.Labels, _labels.Count - spot.Labels);
        _jumps.RemoveRange(spot.Jumps, _jumps.Count - spot.Jumps);
    }

    /// <summary>How many bytes so far: a label is bound here.</summary>
    internal int Position => _bytes.Count;

    /// <summary>A new label, to jump to before or after it is bound.</summary>
    internal int Label()
    {
        _labels.Add(-1);
        return _labels.Count - 1;
    }

    /// <summary>The place later jumps to <paramref name="label"/> reach.</summary>
    internal void Bind(int label) => _labels[label] = _bytes.Count;

    internal void Emit(params byte[] bytes) => _bytes.AddRange(bytes);

    internal void Emit(ReadOnlySpan<byte> bytes) => _bytes.AddRange(bytes.ToArray());

    internal void Int32(int value) => Emit(MemoryMarshal.AsBytes(new ReadOnlySpan<int>(ref value)));

    internal void Int64(long value) => Emit(MemoryMarshal.AsBytes(new ReadOnlySpan<long>(ref value)));

    /// <summary>Jumps to <paramref name="label"/>.</summary>
    internal void Jump(int label)
    {
        Pad(5);
        Emit(0xE9);
        Fixup(label);
    }

    /// <summary>Jumps to <paramref name="label"/> when <paramref name="condition"/> holds.</summary>
    internal void JumpIf(Cc condition, int label)
    {
        Pad(6);
        Emit(0x0F, (byte)condition);
        Fixup(label);
    }

    /// <summary><c>mov reg, imm64</c>.</summary>
    internal void Load(Reg reg, long value)
    {
        Emit((byte)(0x48 | (byte)reg >> 3), (byte)(0xB8 | ((byte)reg & 7)));
        Int64(value);
    }

    /// <summary><c>mov reg32/reg64, [base+disp]</c>.</summary>
    internal void Load(Reg reg, Reg @base, int disp, bool wide = true)
    {
        Emit((byte)((wide ? 0x48 : 0x40) | ((byte)reg >> 3 << 2) | ((byte)@base >> 3)), 0x8B);
        Modrm(reg, @base, disp);
    }

    /// <summary><c>cmp [base+disp], imm</c>: 32 bits, or 8 with <paramref name="byteWide"/>.</summary>
    internal void CompareMemory(Reg @base, int disp, int value, bool byteWide = false)
    {
        Emit((byte)(0x40 | ((byte)@base >> 3)), byteWide ? (byte)0x80 : value is >= -128 and <= 127 ? (byte)0x83 : (byte)0x81);
        Modrm((Reg)7, @base, disp);
        if (byteWide || value is >= -128 and <= 127) Emit(unchecked((byte)value));
        else Int32(value);
    }

    /// <summary><c>call reg</c>, <c>test al, al</c>.</summary>
    internal void Call(Reg reg) => Emit(0xFF, (byte)(0xD0 | ((byte)reg & 7)));

    internal void TestAl() => Emit(0x84, 0xC0);

    /// <summary>The code, with every jump resolved. Null when a jump has no label to go to.</summary>
    internal byte[]? Finish()
    {
        var code = _bytes.ToArray();
        foreach (var (at, label) in _jumps)
        {
            if (label >= _labels.Count || _labels[label] < 0) return null;
            MemoryMarshal.Write(code.AsSpan(at), _labels[label] - (at + 4));
        }
        return code;
    }

    private void Fixup(int label)
    {
        _jumps.Add((_bytes.Count, label));
        Int32(0);
    }

    // mod=10 with disp32: [base+disp32]; none of the bases is rsp or rip.
    private void Modrm(Reg reg, Reg @base, int disp)
    {
        Emit((byte)(0x80 | (((byte)reg & 7) << 3) | ((byte)@base & 7)));
        Int32(disp);
    }

    // A 5 or 6 byte jump that ends on a 32-byte boundary, or starts on the line before the one it ends on, is moved to the next line.
    private void Pad(int length)
    {
        if (!PadJumps) return;
        var end = _bytes.Count + length;
        if ((end & 31) != 0 && (_bytes.Count >> 5) == ((end - 1) >> 5)) return;
        while ((_bytes.Count & 31) != 0) Emit(0x90);
    }

    /// <summary>Whether this CPU is one of Intel's family 6 models whose jumps cost more over a 32-byte line's end.</summary>
    internal static bool NeedsJumpPad()
    {
        if (!X86Base.IsSupported) return false;
        var vendor = X86Base.CpuId(0, 0);
        var name = $"{(char)(byte)vendor.Ebx}{(char)(byte)(vendor.Ebx >> 8)}{(char)(byte)(vendor.Ebx >> 16)}{(char)(byte)(vendor.Ebx >> 24)}" +
                   $"{(char)(byte)vendor.Edx}{(char)(byte)(vendor.Edx >> 8)}{(char)(byte)(vendor.Edx >> 16)}{(char)(byte)(vendor.Edx >> 24)}" +
                   $"{(char)(byte)vendor.Ecx}{(char)(byte)(vendor.Ecx >> 8)}{(char)(byte)(vendor.Ecx >> 16)}{(char)(byte)(vendor.Ecx >> 24)}";
        if (name != "GenuineIntel") return false;
        var eax = (uint)X86Base.CpuId(1, 0).Eax;
        var model = (eax >> 4 & 0xF) | (eax >> 12 & 0xF0);
        return (eax >> 8 & 0xF) == 6 && (model is 0x4E or 0x55 or 0x5E or 0x8E or 0x9E or 0xA5 or 0xA6);
    }
}
