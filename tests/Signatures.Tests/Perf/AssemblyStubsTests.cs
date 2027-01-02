using HOI4ModLoader;
using Performance;
using Reloaded.Assembler;

namespace Signatures.Tests.Perf;

/// <summary>The two assembly stubs on paper: the places they jump to are where the game's own jumps go, and the code assembles to what the reference emits.</summary>
[Collection("Fasm")]
public class AssemblyStubsTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    private static byte[] Assemble(params string[] code)
    {
        using var assembler = new Assembler();
        return assembler.Assemble(code, 64);
    }

    [Fact]
    public unsafe void ThePairLoopsDistanceCheckGoesWhereItsOwnJgeGoesAndTheCodeIsTheCheckThenTheSevenBytes()
    {
        var site = Game.Value.FindAll(Performance.Signatures.PairPreFilter);
        var at = Assert.Single(site);
        var next = PairPreFilter.Next(at);
        Assert.Equal(at + 0xC7 + 9 + 0x10C, next);
        Assert.Equal(0x8B, *(byte*)next);                       // mov eax,[rbp+120h]: the next pair
        Assert.Equal(0x85, *(byte*)(next + 1));
        Assert.Equal(0x89, *(byte*)at);                          // the seven bytes replaced
        Assert.Equal(0x44, *(byte*)(at + 3));

        var code = Assemble(PairPreFilter.Code(next));
        byte[] expected = [0x8B, 0x0E, 0x2B, 0x4F, 0x04, 0x8B, 0x56, 0xFC, 0x2B, 0x17, 0x0F, 0xAF, 0xC9, 0x0F, 0xAF, 0xD2, 0x01, 0xD1, 0x44, 0x39, 0xF1];
        Assert.True(code.AsSpan().StartsWith(expected.AsSpan()), Convert.ToHexString(code));
        // Then jl over the jump to the next pair (mov rax, next; jmp rax), and the seven bytes.
        var p = expected.Length;
        if (code[p] == 0x0F) { Assert.Equal(0x8C, code[p + 1]); p += 6; } else { Assert.Equal(0x7C, code[p]); p += 2; }
        Assert.Equal(0x48, code[p]);
        Assert.Equal(0xB8, code[p + 1]);
        Assert.Equal((ulong)next, BitConverter.ToUInt64(code, p + 2));
        Assert.Equal(0xFF, code[p + 10]);
        Assert.Equal(0xE0, code[p + 11]);
        Assert.Equal(new byte[] { 0x89, 0x45, 0xA0, 0x44, 0x89, 0x6D, 0xA4 }, code.AsSpan(p + 12, 7).ToArray());
        Assert.Equal(p + 19, code.Length);
    }

    [Fact]
    public unsafe void TheFrustumLoopsCullAndPassAreTheGamesOwnAndTheCodeIsTheVectorDotProduct()
    {
        var at = Assert.Single(Game.Value.FindAll(Performance.Signatures.WorkerFrustum));
        var cull = WorkerFrustum.Cull(at);
        var pass = WorkerFrustum.Pass(at);
        Assert.Equal(at + 0x85 + 6 + 0x8D, cull);
        Assert.Equal(0xFF, *(byte*)cull);                        // inc edi: the cull path
        Assert.Equal(0xC7, *(byte*)(cull + 1));
        Assert.Equal(at + 0x9C, pass);
        Assert.Equal(0x4D, *(byte*)pass);                        // mov r11,[r13+49E8h]: the pass path
        Assert.Equal(0x8B, *(byte*)(pass + 1));
        // The back jump of the game's loop goes to the site: the stub runs the whole loop itself and never returns there.
        Assert.Equal(0x0F, *(byte*)(at + 0x96));
        Assert.Equal(0x8C, *(byte*)(at + 0x97));
        Assert.Equal(at, at + 0x92 + 10 + *(int*)((byte*)at + 0x98));

        var code = Assemble(WorkerFrustum.Code(cull, pass));
        var head = new byte[] { 0x0F, 0x10, 0x01, 0xF2, 0x0F, 0x10, 0x49, 0x0C, 0xF3, 0x0F, 0x10, 0x59, 0x14, 0x0F, 0x16, 0xCB };
        var body = new byte[] { 0x0F, 0x10, 0x52, 0xF8, 0x0F, 0x57, 0xDB, 0x0F, 0xC2, 0xDA, 0x01, 0x0F, 0x28, 0xE0, 0x0F, 0x54, 0xE3, 0x0F, 0x55, 0xD9, 0x0F, 0x56, 0xE3, 0x0F, 0x59, 0xE2, 0x0F, 0x28, 0xDC, 0x0F, 0xC6, 0xDB, 0x55, 0xF3, 0x0F, 0x58, 0xE3, 0x0F, 0x12, 0xDC, 0xF3, 0x0F, 0x58, 0xE3, 0x0F, 0xC6, 0xD2, 0xFF, 0xF3, 0x0F, 0x58, 0xE2, 0x0F, 0x2F, 0xE6 };
        Assert.True(code.AsSpan().StartsWith(head.AsSpan()), Convert.ToHexString(code));
        Assert.True(code.AsSpan(16).StartsWith(body.AsSpan()), Convert.ToHexString(code));
        // Then jbe over the cull jump (mov rax, cull; jmp rax), the step, a jl back to the loop's top (byte 16), and mov rax, pass; jmp rax.
        var p = 16 + body.Length;
        if (code[p] == 0x0F) { Assert.Equal(0x86, code[p + 1]); p += 6; } else { Assert.Equal(0x76, code[p]); p += 2; }
        Assert.Equal(0x48, code[p]); Assert.Equal(0xB8, code[p + 1]);
        Assert.Equal((ulong)cull, BitConverter.ToUInt64(code, p + 2));
        Assert.Equal(0xFF, code[p + 10]); Assert.Equal(0xE0, code[p + 11]);
        p += 12;
        Assert.Equal(new byte[] { 0x48, 0x83, 0xC2, 0x10, 0x49, 0xFF, 0xC1, 0x49, 0x83, 0xF9, 0x04 }, code.AsSpan(p, 11).ToArray());
        p += 11;
        if (code[p] == 0x0F) { Assert.Equal(0x8C, code[p + 1]); Assert.True(16 == p + 6 + BitConverter.ToInt32(code, p + 2), $"{Convert.ToHexString(code)} p={p}"); p += 6; }
        else { Assert.Equal(0x7C, code[p]); Assert.True(16 == p + 2 + (sbyte)code[p + 1], $"{Convert.ToHexString(code)} p={p}"); p += 2; }
        Assert.Equal(0x48, code[p]); Assert.Equal(0xB8, code[p + 1]);
        Assert.Equal((ulong)pass, BitConverter.ToUInt64(code, p + 2));
        Assert.Equal(0xFF, code[p + 10]); Assert.Equal(0xE0, code[p + 11]);
        Assert.Equal(p + 12, code.Length);
    }
}
