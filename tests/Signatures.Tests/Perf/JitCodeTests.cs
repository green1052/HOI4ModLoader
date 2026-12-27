using System.Runtime.InteropServices;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// Generated code in executable memory: written through one view of a mapping and called through another, which is
/// execute and read only; its jumps resolve; and the system is told how to unwind through it.
/// </summary>
public unsafe partial class JitCodeTests
{
    [LibraryImport("ntdll.dll")] private static partial nint RtlLookupFunctionEntry(nint address, out ulong imageBase, nint history);

    private static nint Run(byte[]? code, Frame frame)
    {
        Assert.NotNull(code);
        var at = JitCode.Commit(code, frame);
        Assert.NotEqual(0, at);
        Assert.True(JitCode.IsExecuteRead(at));
        Assert.Equal(0, (nint)at & 31); // every function begins at 32 bytes
        return at;
    }

    [Fact]
    public void ALeafComparesAndBranches()
    {
        var a = new X64Writer();
        var same = a.Label();
        var end = a.Label();
        a.Emit(0x48, 0x39, 0xD1);             // cmp rcx, rdx
        a.JumpIf(Cc.Equal, same);
        a.Emit(0x31, 0xC0);                  // xor eax, eax
        a.Jump(end);
        a.Bind(same);
        a.Load(Reg.Rax, 1);
        a.Bind(end);
        a.Emit(0xC3);                        // ret
        var call = (delegate* unmanaged<nint, nint, int>)Run(a.Finish(), Frame.Leaf);
        Assert.Equal(1, call(5, 5));
        Assert.Equal(0, call(5, 6));
    }

    [Fact]
    public void AFrameIsMadeAndUndoneAroundACall()
    {
        var leaf = new X64Writer();
        leaf.Emit(0x48, 0x8D, 0x04, 0x11, 0xC3); // lea rax,[rcx+rdx]; ret
        var add = Run(leaf.Finish(), Frame.Leaf);

        // The triggers' prologue and epilogue; the sum comes back through rax and the 7 survives the call in rsi.
        var a = new X64Writer();
        a.Emit(0xF3, 0x0F, 0x1E, 0xFA);               // endbr64
        a.Emit(0x53, 0x56, 0x57, 0x48, 0x83, 0xEC, 0x20); // push rbx, rsi, rdi; sub rsp,20
        a.Emit(0x48, 0x89, 0xD3);                     // mov rbx,rdx
        a.Emit(0x48, 0x89, 0x4C, 0x24, 0x08);         // mov [rsp+8],rcx
        a.Emit(0xBE, 0x07, 0x00, 0x00, 0x00);         // mov esi,7
        a.Emit(0x48, 0x8B, 0x4C, 0x24, 0x08, 0x48, 0x89, 0xDA); // mov rcx,[rsp+8]; mov rdx,rbx
        a.Load(Reg.Rax, add);
        a.Call(Reg.Rax);
        a.Emit(0x48, 0x03, 0xC6);                     // add rax,rsi
        a.Emit(0x48, 0x83, 0xC4, 0x20, 0x5F, 0x5E, 0x5B, 0xC3); // add rsp,20; pop rdi, rsi, rbx; ret
        var code = a.Finish()!;
        var at = Run(code, Frame.Trigger);
        var call = (delegate* unmanaged<nint, nint, long>)at;
        Assert.Equal(24, call(10, 7));
        Assert.Equal(0, call(-7, 0));

        // The system is told how to unwind through the frame: an entry covers it, with the prologue's codes.
        var entry = (uint*)RtlLookupFunctionEntry(at, out var imageBase, 0);
        Assert.True(entry != null);
        Assert.Equal(at, (nint)(imageBase + entry[0]));
        Assert.Equal(at + code.Length, (nint)(imageBase + entry[1]));
        var unwind = (byte*)(imageBase + entry[2]);
        Assert.Equal(1, unwind[0]);
        Assert.Equal(11, unwind[1]);
        Assert.Equal(4, unwind[2]);
    }

    [Fact]
    public void AJumpWithoutAPlaceToGoIsNotCode()
    {
        var a = new X64Writer();
        var missing = a.Label();
        a.Jump(missing);
        Assert.Null(a.Finish());
        a.Bind(missing);
        Assert.NotNull(a.Finish());
    }

    [Fact]
    public void MemoryAndRegisterFormsAreWrittenAsIntended()
    {
        // mov rax,[rsi+145Ah]; cmp byte [rdi+8],0; cmp dword [rcx+0C],5; mov r8,imm64
        var a = new X64Writer();
        a.Load(Reg.Rax, Reg.Rsi, 0x145A);
        a.CompareMemory(Reg.Rdi, 8, 0, byteWide: true);
        a.CompareMemory(Reg.Rcx, 0xC, 5);
        a.Load(Reg.R8, 0x1122334455667788);
        Assert.Equal("488B865A1400004080BF08000000004083B90C0000000549B88877665544332211", Convert.ToHexString(a.Finish()!));
    }
}
