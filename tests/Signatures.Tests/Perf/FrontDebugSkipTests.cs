using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The block a front's update ends with in the installed game: where it begins, the empty function it asks, and the
/// function's end the skip jumps to.
/// </summary>
public unsafe class FrontDebugSkipTests
{
    [Fact]
    public void TheBlocksPlacesAreWhereTheInstalledGameHasThem()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = image.FindAll(Performance.Signatures.FrontDebugLoop)[0];
        var function = image.Function(at);
        var places = FrontDebugSkip.Read(image, at, function);
        Assert.Equal(at - 0x24, places.Site);
        Assert.Equal(at + 0xB73, places.End);
        Assert.Equal(function.End - 0x51, places.End); // the epilogue: mov rbx,[rsp+180h]; add rsp,140h; pop r15 ...
        Assert.Equal(image.Base + 0x1542E0, places.Stub);
        Assert.Equal(0xC2u, *(uint*)places.Stub & 0xFFFFFF); // ret 0
        // mov rcx,[rip+disp32]; call rel32: the argument is a global of the game's data, the call the empty function.
        Assert.Equal((byte)0x48, *(byte*)places.Site);
        Assert.Equal((byte)0x8B, *(byte*)(places.Site + 1));
        Assert.Equal((byte)0x0D, *(byte*)(places.Site + 2));
        Assert.Equal(places.Stub, places.Site + 12 + *(int*)(places.Site + 8));
        var argument = places.Site + 7 + *(int*)(places.Site + 3);
        Assert.True(image.InData(argument, 8));
        // je rel32 right before the loop: to the function's end.
        Assert.Equal((byte)0x0F, *(byte*)(at - 6));
        Assert.Equal((byte)0x84, *(byte*)(at - 5));
        Assert.Equal(places.End, at + *(int*)(at - 4));
        // The end restores what the block changes and returns: mov rbx,[rsp+180h]; add rsp,140h; pop r15; pop r14; pop
        // r13; pop r12; pop rdi; pop rsi; pop rbp; ret.
        Assert.Equal("488B9C24800100004881C440010000415F415E415D415C5F5E5DC3", Convert.ToHexString(new ReadOnlySpan<byte>((void*)places.End, 0x1B)));
    }
}
