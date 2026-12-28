using System.Runtime.InteropServices;
using HOI4ModLoader;
using Iced.Intel;

namespace Performance;

/// <summary>
/// Every hooked function's shape, as the installed game has it, kept in <see cref="Contracts"/>: the offsets its code
/// reads its objects' fields at, and (strictly) its instructions with what moves in a new build left out. Before a
/// pattern's hit is handed out (<see cref="Sig.BodyContract"/>), the function it lies in is read as the game shipped
/// it and hashed the same way; one that is not as expected is refused, so the hook that needs it stays off (its
/// part logs it) instead of running against fields that moved. The mode: 0 off, 1 the offsets, 2 the instructions
/// too.
/// </summary>
internal static unsafe partial class BodyContracts
{
    private static int _mode;
    private static Dictionary<ulong, (string Name, ulong Offsets, ulong Code)[]> ByPattern = [];
    private static readonly HashSet<string> Verified = [], Slept = [];

    /// <summary>Shows every hit to the contract check from now on; nothing is checked in mode 0.</summary>
    internal static void Install(int mode)
    {
        _mode = mode;
        if (mode == 0) return;
        ByPattern = Contracts.GroupBy(c => c.Pattern).ToDictionary(g => g.Key, g => g.Select(c => (c.Name, c.Offsets, c.Code)).ToArray());
        Sig.BodyContract = Hold;
    }

    /// <summary>Whether the function the hit lies in is as its contract has it; a pattern without one is not held.</summary>
    internal static bool Hold(string pattern, nint at)
    {
        if (!ByPattern.TryGetValue(Pattern(pattern), out var contracts)) return true;
        var (begin, end) = Sig.Function(at);
        var (offsets, code) = begin == 0 ? (0UL, 0UL) : Hashes(Sig.Code(begin, end), (ulong)begin);
        foreach (var (_, wanted, strict) in contracts)
            if (wanted == offsets && (_mode == 1 || strict == code))
            {
                Verified.Add(contracts[0].Name);
                return true;
            }
        Slept.Add(contracts[0].Name);
        return false;
    }

    /// <summary>One line in the log: how many of the contracts asked about held, and which sleep.</summary>
    internal static void Report(Logger log)
    {
        var slept = string.Join(", ", Slept);
        if (Slept.Count > 0) log.Info($"body contracts (mode {_mode}): {Verified.Count}/{Verified.Count + Slept.Count} verified, {Slept.Count} sleeping [{slept}]");
        else if (Verified.Count > 0) log.Info($"body contracts (mode {_mode}): {Verified.Count}/{Verified.Count} verified (0 slept)");
    }

    /// <summary>The signature's pattern as one word: its bytes in FNV-1a.</summary>
    internal static ulong Pattern(string pattern)
    {
        var hash = Basis;
        foreach (var b in MemoryMarshal.AsBytes(pattern.AsSpan())) hash = Mix(hash, b);
        return hash;
    }

    /// <summary>
    /// A function's two hashes over its code. The offsets: the displacement of every memory operand that names a
    /// field (a register's, neither rip-relative nor an absolute address), in order. The code: every instruction's
    /// length and bytes with what moves in a new build left out (jump and call distances, rip-relative and absolute
    /// addresses, 64-bit immediates); a byte that is no instruction stands for itself.
    /// </summary>
    internal static (ulong Offsets, ulong Code) Hashes(ReadOnlySpan<byte> code, ulong address)
    {
        var offsets = Basis;
        var instructions = Basis;
        var decoder = Decoder.Create(64, code.ToArray(), address, DecoderOptions.None);
        var end = address + (ulong)code.Length;
        while (decoder.IP < end)
        {
            var at = (int)(decoder.IP - address);
            var instruction = decoder.Decode();
            var length = instruction.Length;
            if (instruction.IsInvalid || decoder.IP > end)
            {
                length = 1;
                decoder.IP = address + (ulong)at + 1;
            }
            var memory = MemoryOperand(instruction);
            var rip = memory && instruction.IsIPRelativeMemoryOperand;
            var immediate = Immediate(instruction);
            var branch = instruction.Op0Kind == OpKind.NearBranch64 ? (instruction.Length == 2 ? 1 : 4) : 0; // a short jump or call is two bytes
            var field = memory && !rip && (instruction.MemoryBase != Register.None || instruction.MemoryIndex != Register.None);
            if (field) offsets = Mix(offsets, instruction.MemoryDisplacement64);

            instructions = Mix(instructions, (byte)length);
            for (var i = 0; i < length; i++)
            {
                // What moves: the branch distance at the end, the address before the immediate, or a 64-bit immediate.
                var left = length - i;
                var moves = left <= branch
                    || immediate == 8 && left <= 8
                    || memory && !field && left <= immediate + instruction.MemoryDisplSize && left > immediate;
                instructions = Mix(instructions, moves ? (byte)0 : code[at + i]);
            }
        }
        return (offsets, instructions);
    }

    /// <summary>Whether an operand of the instruction is a memory one (the memory properties are defined then only).</summary>
    private static bool MemoryOperand(Instruction instruction)
    {
        for (var k = 0; k < instruction.OpCount; k++)
            if (instruction.GetOpKind(k) is OpKind.Memory or OpKind.MemorySegSI or OpKind.MemorySegESI or OpKind.MemorySegRSI or OpKind.MemorySegDI
                    or OpKind.MemorySegEDI or OpKind.MemorySegRDI or OpKind.MemoryESDI or OpKind.MemoryESEDI or OpKind.MemoryESRDI)
                return true;
        return false;
    }

    /// <summary>The bytes of the instruction's last operand when it is an immediate.</summary>
    private static int Immediate(Instruction instruction) => instruction.OpCount == 0 ? 0 : instruction.GetOpKind(instruction.OpCount - 1) switch
    {
        OpKind.Immediate8 or OpKind.Immediate8to16 or OpKind.Immediate8to32 or OpKind.Immediate8to64 => 1,
        OpKind.Immediate16 => 2,
        OpKind.Immediate32 or OpKind.Immediate32to64 => 4,
        OpKind.Immediate64 => 8,
        _ => 0,
    };

    private const ulong Basis = 14695981039346656037, Prime = 1099511628211;
    private static ulong Mix(ulong hash, byte b) => (hash ^ b) * Prime;
    private static ulong Mix(ulong hash, ulong value)
    {
        for (var i = 0; i < 8; i++) hash = Mix(hash, (byte)(value >> (8 * i)));
        return hash;
    }
}
