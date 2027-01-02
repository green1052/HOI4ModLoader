using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;
using Reloaded.Assembler;

namespace Signatures.Tests.Perf;

/// <summary>The reference-pointer getters on paper: both have the shape the patch is made for, name one assert flag, and the code put over their first bytes says what it should.</summary>
[Collection("Fasm")]
public class RefPtrFastTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [Fact]
    public unsafe void BothGettersHaveTheShapeAndNameOneAssertFlag()
    {
        var game = Game.Value;
        var mut = game.FindAll(Performance.Signatures.RefPtrMut);
        var constant = game.FindAll(Performance.Signatures.RefPtrConst);
        Assert.Single(mut);
        Assert.Single(constant);
        Assert.NotEqual(mut[0], constant[0]);
        nint flag = 0;
        foreach (var at in new[] { mut[0], constant[0] })
        {
            Assert.True(RefPtrFast.Shaped((byte*)at, RefPtrFast.Shape));
            var own = RefPtrFast.Flag(at);
            if (flag == 0) flag = own;
            Assert.Equal(flag, own);
            // The return of [rcx] the game jumps to when the flag is 0.
            Assert.Equal(0x48, *(byte*)(at + 0x6F));
            Assert.Equal(0x8B, *(byte*)(at + 0x6F + 1));
            Assert.Equal(0x01, *(byte*)(at + 0x6F + 2));
        }
        // A getter without the frame is not of the shape.
        fixed (byte* other = new byte[32])
        {
            other[0] = 0x48;
            Assert.False(RefPtrFast.Shaped(other, RefPtrFast.Shape));
        }
    }

    [Fact]
    public void TheCodeComparesTheFlagReturnsThePointerOrMakesTheGamesFrame()
    {
        var code = RefPtrFast.Code(unchecked((nint)0x141369FFD1UL));
        Assert.StartsWith("use64", code[0]);
        using var assembler = new Assembler();
        var bytes = assembler.Assemble(code, 64);
        // mov rax, imm64; cmp byte [rax], 0; jne +4; mov rax, [rcx]; ret; push rbx (53, no redundant prefix); sub rsp,30h; mov rbx,rcx (89 /r)
        var expected = new List<byte> { 0x48, 0xB8 };
        expected.AddRange(BitConverter.GetBytes(0x141369FFD1UL));
        expected.AddRange([0x80, 0x38, 0x00, 0x75, 0x04, 0x48, 0x8B, 0x01, 0xC3, 0x53, 0x48, 0x83, 0xEC, 0x30, 0x48, 0x89, 0xCB]);
        Assert.True(expected.SequenceEqual(bytes), $"assembled {Convert.ToHexString(bytes)}");
        Assert.True(bytes.Length <= 48);
    }
}
