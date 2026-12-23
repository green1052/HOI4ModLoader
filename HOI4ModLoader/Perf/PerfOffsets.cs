using System.Runtime.InteropServices;
using Iced.Intel;

namespace HOI4ModLoader;

/// <summary>
/// Struct offsets the perf features need, read from the game's own code instead of hardcoded, so a game update that
/// moves them is followed (one that hides one leaves it 0, and the feature that needs it off). Windows x64 code only.
/// </summary>
internal static unsafe class PerfOffsets
{
    /// <summary>
    /// Fills the offsets of <paramref name="targets"/> from the code at its function addresses.
    /// </summary>
    internal static void Resolve(ref PerfState targets)
    {
        (targets.worker_index_offset, targets.worker_priority_offset) = WorkerEntry(Window(targets.worker_entry, 0x80), (ulong)targets.worker_entry);
        targets.wake_state_offset = WakeState(Window(targets.worker_sleep, 0x80), (ulong)targets.worker_sleep);
        targets.gamestate_speed_offset = GamestateSpeed(Window(targets.speed_timer, 0x80), (ulong)targets.speed_timer);
        targets.gamestate_num_players_offset = GamestatePlayers(Window(targets.tick_execute, 0x280), (ulong)targets.tick_execute);
        (targets.idler_paused_offset, targets.idler_modal_offset) =
            IdlerPause(Window(targets.idler_idle, 0x2600), (ulong)targets.idler_idle, (ulong)targets.speed_timer);
        targets.gamestate_navy_offset = GamestateNavy(Window(targets.daily_update, 0x500), (ulong)targets.daily_update, (ulong)targets.navy_daily);
        (targets.modifier_defs_ptr_addr, targets.modifier_stride, targets.modifier_dlc_mask_offset, targets.modifier_flags_offset) =
            ModifierLayout(Window(targets.modifier_get_value, 0x120), (ulong)targets.modifier_get_value);
    }

    /// <summary>The bytes at <paramref name="at"/>, as the decoders take them: the running game's, or a mapped exe's.</summary>
    private static byte[] Window(nint at, int length) => new ReadOnlySpan<byte>((void*)at, length).ToArray();

    /// <summary>
    /// A worker's index and priority offsets, from the worker thread's function:
    /// <c>mov edx,[worker+index]; call ..; mov ecx,[worker+priority]</c>. (0, 0) unless both are found and differ.
    /// </summary>
    internal static (int Index, int Priority) WorkerEntry(byte[] code, ulong ip)
    {
        var (index, called) = (0, false);
        foreach (var i in Decode(code, ip, true))
        {
            if (i.Mnemonic == Mnemonic.Call) called |= index != 0;
            if (i.Mnemonic != Mnemonic.Mov || i.Op0Kind != OpKind.Register || i.Op1Kind != OpKind.Memory || !IsNonStackDisplacement(i)) continue;
            if (i.Op0Register == Register.EDX && index == 0) index = (int)Displacement(i);
            else if (called && i.Op0Register == Register.ECX)
                return index != (int)Displacement(i) ? (index, (int)Displacement(i)) : (0, 0);
        }
        return (0, 0);
    }

    /// <summary>
    /// A worker's wake-state field, from its sleep function: <c>cmp [worker+state], 2</c> (a byte in 1.20.2.1, so any size
    /// matches). 0 when not found.
    /// </summary>
    internal static int WakeState(byte[] code, ulong ip)
    {
        foreach (var i in Decode(code, ip, true))
            if (ComparesFieldWith(i, 2)) return (int)Displacement(i);
        return 0;
    }

    /// <summary>CGameState's speed, from its speed timer: <c>mov eax,[gamestate+speed]</c>. 0 when not found.</summary>
    internal static int GamestateSpeed(byte[] code, ulong ip)
    {
        foreach (var i in Decode(code, ip, true))
            if (i.Mnemonic == Mnemonic.Mov && i.Op0Register == Register.EAX && i.Op1Kind == OpKind.Memory && IsNonStackDisplacement(i))
                return (int)Displacement(i);
        return 0;
    }

    /// <summary>CGameState's player count, from the tick command's Execute: <c>cmp [gamestate+players], 1; jle</c>. 0 when not found.</summary>
    internal static int GamestatePlayers(byte[] code, ulong ip)
    {
        var all = Decode(code, ip, false);
        for (var k = 1; k < all.Count; k++)
            if (ComparesFieldWith(all[k - 1], 1) && JumpsIf(all[k], ConditionCode.le)) return (int)Displacement(all[k - 1]);
        return 0;
    }

    /// <summary>
    /// CIdler's paused and modal bytes, from its Idle function: two <c>cmp byte [idler+X], 0; jnz</c> in a row among the 80
    /// instructions before the call to the speed timer. (0, 0) when not found.
    /// </summary>
    internal static (int Paused, int Modal) IdlerPause(byte[] code, ulong ip, ulong timer)
    {
        var all = Decode(code, ip, false);
        var call = all.FindIndex(instruction => CallsTo(instruction, timer));
        if (call < 0) return (0, 0);
        var checks = new List<(Register Base, int Offset)>();
        for (var k = Math.Max(0, call - 80); k < call - 1; k++)
            if (ComparesFieldWith(all[k], 0, MemorySize.UInt8) && JumpsIf(all[k + 1], ConditionCode.ne))
                checks.Add((all[k].MemoryBase, (int)Displacement(all[k])));
        for (var k = 1; k < checks.Count; k++)
            if (checks[k].Base == checks[k - 1].Base && checks[k].Offset != checks[k - 1].Offset && checks[k].Offset - checks[k - 1].Offset <= 0x20)
                return (checks[k - 1].Offset, checks[k].Offset);
        return (0, 0);
    }

    /// <summary>
    /// CGameState's navy manager pointer, from the daily update: <c>lea rcx,[gamestate+navy]; call ..; mov rcx,rax; call NavyDaily</c>.
    /// 0 when not found.
    /// </summary>
    internal static int GamestateNavy(byte[] code, ulong ip, ulong navyDaily)
    {
        var all = Decode(code, ip, false);
        for (var call = 0; call < all.Count; call++)
        {
            if (!CallsTo(all[call], navyDaily)) continue;
            for (var k = call - 1; k >= Math.Max(0, call - 8); k--)
                if (all[k] is { Mnemonic: Mnemonic.Lea, Op0Kind: OpKind.Register, Op0Register: Register.RCX, Op1Kind: OpKind.Memory } lea
                    && IsNonStackDisplacement(lea))
                    return (int)Displacement(lea);
        }
        return 0;
    }

    /// <summary>
    /// The modifier definitions as CModifier::GetValue reads them: the address of the game's pointer to them, and in a
    /// definition its size and the DLC-mask and flags fields. All 0 when one isn't found.
    /// </summary>
    internal static (nint Definitions, int Stride, int DlcMask, int Flags) ModifierLayout(byte[] code, ulong ip)
    {
        long definitions = 0;
        var (stride, dlcMask, flags) = (0, 0, 0);
        foreach (var i in Decode(code, ip, true))
        {
            if (definitions == 0)
            {
                // Iced resolves a rip-relative operand to the address it reads (next instruction + displacement).
                if (i.Mnemonic == Mnemonic.Mov && i.Op0Register == Register.RCX && i.MemoryBase == Register.RIP && i.MemorySize == MemorySize.UInt64)
                    definitions = (long)i.MemoryDisplacement64;
            }
            else if (stride == 0)
            {
                if (i.Mnemonic == Mnemonic.Imul && i.OpCount == 3 && i.Op0Kind == OpKind.Register && i.Op1Kind == OpKind.Register
                    && Immediate(i, 2) is >= 0x40 and <= 0x200)
                    stride = (int)i.GetImmediate(2);
            }
            else if (dlcMask == 0)
            {
                if (i.Mnemonic == Mnemonic.Cmp && i.Op0Kind == OpKind.Memory && i.MemorySize == MemorySize.UInt32 && i.MemoryIndex != Register.None
                    && i.Op1Kind == OpKind.Register && Displacement(i) > 0 && Displacement(i) < stride)
                    dlcMask = (int)Displacement(i);
            }
            else if (i.Mnemonic == Mnemonic.Mov && i.Op0Register == Register.ECX && i.Op1Kind == OpKind.Memory && i.MemorySize == MemorySize.UInt32
                && i.MemoryIndex != Register.None && Displacement(i) > 0 && Displacement(i) < stride)
            {
                flags = (int)Displacement(i);
                break;
            }
        }
        return definitions != 0 && stride != 0 && dlcMask != 0 && flags != 0 ? ((nint)definitions, stride, dlcMask, flags) : default;
    }

    // ---- decoding ----

    /// <summary>The instructions in [ip, +code.Length), decoded linearly: an invalid one steps a byte. Stops at padding (int3) when asked.</summary>
    private static List<Instruction> Decode(byte[] code, ulong ip, bool stopAtInt3)
    {
        var decoder = Decoder.Create(64, code, ip, DecoderOptions.None);
        var list = new List<Instruction>(code.Length / 3);
        while (decoder.IP < ip + (ulong)code.Length)
        {
            var at = decoder.IP;
            var instruction = decoder.Decode();
            if (stopAtInt3 && instruction.Code == Code.Int3) break;
            if (instruction.IsInvalid) decoder.IP = at + 1;
            else list.Add(instruction);
        }
        return list;
    }

    /// <summary>
    /// A <c>[reg+disp]</c> operand that is a struct field: not the stack, not rip-relative, no index register, and a
    /// displacement a field could have.
    /// </summary>
    private static bool IsNonStackDisplacement(in Instruction instruction) =>
        instruction.MemoryBase != Register.None && instruction.MemoryBase != Register.RSP && instruction.MemoryBase != Register.RIP
        && instruction.MemoryIndex == Register.None && Displacement(instruction) is > 0 and <= 0x10000;

    /// <summary>The memory operand's displacement, signed.</summary>
    private static long Displacement(in Instruction instruction) =>
        instruction.MemoryDisplSize == 8 ? (long)instruction.MemoryDisplacement64 : (int)instruction.MemoryDisplacement32;

    /// <summary><c>cmp [reg+disp], value</c>, of <paramref name="size"/> bytes (the default: any).</summary>
    private static bool ComparesFieldWith(in Instruction instruction, long value, MemorySize size = default) =>
        instruction.Mnemonic == Mnemonic.Cmp && instruction.Op0Kind == OpKind.Memory && IsNonStackDisplacement(instruction)
        && (size == default || instruction.MemorySize == size) && Immediate(instruction, 1) == value;

    /// <summary>The value of operand <paramref name="operand"/> when it is an immediate, else null.</summary>
    private static long? Immediate(in Instruction instruction, int operand)
    {
        if (operand >= instruction.OpCount) return null;
        return instruction.GetOpKind(operand) switch
        {
            OpKind.Immediate8 or OpKind.Immediate16 or OpKind.Immediate32 or OpKind.Immediate64 or OpKind.Immediate8to16
                or OpKind.Immediate8to32 or OpKind.Immediate8to64 or OpKind.Immediate32to64 => (long)instruction.GetImmediate(operand),
            _ => null,
        };
    }

    /// <summary>A direct call to <paramref name="target"/>.</summary>
    private static bool CallsTo(in Instruction instruction, ulong target) =>
        instruction.Mnemonic == Mnemonic.Call && instruction.NearBranchTarget == target;

    /// <summary>A conditional jump on <paramref name="condition"/> (ne: jnz, le: jle).</summary>
    private static bool JumpsIf(in Instruction instruction, ConditionCode condition) =>
        instruction.FlowControl == FlowControl.ConditionalBranch && instruction.ConditionCode == condition;
}
