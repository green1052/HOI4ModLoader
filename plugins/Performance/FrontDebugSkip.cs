using HOI4ModLoader;

namespace Performance;

/// <summary>
/// A front's update ends with a block that builds a text of the front's provinces for a log the game ships without:
/// the function it asks first is left empty (a bare return), and the loop that follows writes its text into a local
/// and throws it away. Here the seven bytes that set the empty function's argument up are replaced by a jump to the
/// function's end, which restores every register the block would have changed; its callers read nothing back.
/// </summary>
internal sealed unsafe class FrontDebugSkip
{
    /// <summary>Where the block's first instruction is, where the function's end is, and the empty function it calls.</summary>
    internal readonly record struct Places(nint Site, nint End, nint Stub);

    internal void Install(Logger log) => Part.Try(log, "the fronts' debug text", () =>
    {
        var at = Sig.Find(Signatures.FrontDebugLoop);
        var places = Read(Image.Game, at, Sig.Function(at));
        _ = Patches.Asm(places.Site, 7, "use64", $"mov rax, 0x{places.End:X}", "jmp rax");
    });

    /// <summary>
    /// The block's places from where its loop begins at <paramref name="at"/> in the function of <paramref name="image"/>:
    /// 0x24 bytes before it the setup of a call to <see cref="Stub"/> (a bare return), and right before the loop a
    /// <c>je rel32</c> to the function's end, which lies in the same function under 0x2000 bytes on.
    /// </summary>
    internal static Places Read(Image image, nint at, (nint Begin, nint End) function)
    {
        var site = at - 0x24;
        ReadOnlySpan<byte> code = new((void*)site, 0x26);
        // mov rcx,[rip+disp32]; call rel32 ... then je rel32.
        if (code[0] != 0x48 || code[1] != 0x8B || code[2] != 0x0D || code[7] != 0xE8 || code[0x1E] != 0x0F || code[0x1F] != 0x84)
            throw new InvalidOperationException("the fronts' debug text does not begin with a call where expected");
        var stub = site + 12 + *(int*)(site + 8);
        var end = at + *(int*)(site + 0x20);
        ReadOnlySpan<byte> ret = new((void*)stub, 3);
        if (!(ret[0] == 0xC3 || (ret[0] == 0xC2 && ret[1] == 0 && ret[2] == 0)))
            throw new InvalidOperationException("the function the fronts' debug text asks is not empty");
        if (!image.InCode(end, 16) || end <= site || end - site >= 0x2000 || end <= function.Begin || end > function.End)
            throw new InvalidOperationException("the fronts' debug text does not end where expected");
        return new Places(site, end, stub);
    }
}
