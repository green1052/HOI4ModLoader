using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The layout the generated code uses, read from the installed game's code: each field is the displacement of the game's
/// own instruction, which the test reads from the instruction's neighbours rather than the way the layout finds it.
/// </summary>
public unsafe class JitLayoutTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    private static byte[] Bytes(nint at, int count) => new Span<byte>((void*)at, count).ToArray();

    /// <summary>The function called at <paramref name="offset"/> of <paramref name="at"/>.</summary>
    private static nint Callee(nint at, int offset)
    {
        Assert.Equal(0xE8, *(byte*)(at + offset));
        return at + offset + 5 + *(int*)(at + offset + 1);
    }

    /// <summary>The displacement after the first <paramref name="pattern"/> within <paramref name="within"/> bytes of <paramref name="at"/>; fails when there is none.</summary>
    private static int Displacement(nint at, byte[] pattern, int within)
    {
        var code = new ReadOnlySpan<byte>((void*)at, within);
        var i = code.IndexOf(pattern);
        Assert.True(i >= 0, $"the game's code does not have {Convert.ToHexString(pattern)} within {within:X} bytes");
        return MemoryMarshal.Read<int>(code[(i + pattern.Length)..]);
    }

    /// <summary>
    /// The game state's table from a tag to its country's index: the load right after the lookup widens the tag, at +0xB8 of
    /// the function CCountryTag::GetCountry calls (it checks two logging flags first; the layout once looked within 0x30 bytes).
    /// </summary>
    [Fact]
    public void TheTagIndexIsTheOneTheGamesOwnLookupReads()
    {
        var image = Game.Value;
        var layout = JitLayout.Resolve(image);
        var country = image.Function(image.FindAll(Performance.Signatures.CountryOfTag)[0]).Begin;
        Assert.Equal(country, layout.CountryOfTag);
        var lookup = Callee(country, 0x10A);
        Assert.Equal(new byte[] { 0x40, 0x53, 0x48, 0x83, 0xEC, 0x30 }, Bytes(lookup, 6));

        var code = new ReadOnlySpan<byte>((void*)lookup, 0x100);
        var i = code.IndexOf(new byte[] { 0x48, 0x63, 0x13, 0x48, 0x8B, 0x81 }); // movsxd rdx,[rbx] (the tag); mov rax,[rcx+d] (the table)
        Assert.True(i > 0x30, "the tag table's load is not after the lookup's logging checks");
        var tagToIndex = MemoryMarshal.Read<int>(code[(i + 6)..]);
        Assert.Equal(0x340, tagToIndex); // the installed game's value
        Assert.NotEqual(0, layout.TagToIndex);
        Assert.Equal(tagToIndex, layout.TagToIndex);
    }

    /// <summary>The country array, the technology list's fields and the ideas' database: each the displacement of the instruction the game uses it in.</summary>
    [Fact]
    public void TheOtherFieldsAreTheOnesTheGamesOwnCodeUses()
    {
        var image = Game.Value;
        var layout = JitLayout.Resolve(image);
        var country = image.Function(image.FindAll(Performance.Signatures.CountryOfTag)[0]).Begin;
        var hasTechnology = image.Pointer(image.VTable(Performance.Signatures.HasTechnologyTriggerClass) + 22 * 8);
        var hasIdea = image.Pointer(image.VTable(Performance.Signatures.HasIdeaTriggerClass) + 22 * 8);
        Assert.Equal(hasTechnology, layout.HasTechnology);
        Assert.Equal(hasIdea, layout.HasIdea);

        // GetCountry: movsxd rcx,eax; mov rax,[rdi+d] (the countries).
        Assert.Equal(Displacement(country, [0x48, 0x63, 0xC8, 0x48, 0x8B, 0x87], 0x140), layout.Countries);
        // The technology list's getter, called at +0x38: mov rax,[rcx+d]; ret.
        var list = Callee(hasTechnology, 0x38);
        Assert.Equal(new byte[] { 0x48, 0x8B, 0x81 }, Bytes(list, 3));
        Assert.Equal(0xC3, *(byte*)(list + 7));
        Assert.Equal(*(int*)(list + 3), layout.CountryTechnology);
        // The lookup, called at +0x50: movsxd r8,[rdx+d] (the technology's id); lea eax,[r8-1]; cmp eax,[rcx+d] (the count); ...; js; mov rax,[rcx+d] (the entries).
        var lookup = Callee(hasTechnology, 0x50);
        Assert.Equal(new byte[] { 0x4C, 0x63, 0x42 }, Bytes(lookup + 4, 3));
        Assert.Equal(*(sbyte*)(lookup + 7), layout.TechnologyId);
        Assert.Equal(Displacement(lookup, [0x41, 0x8D, 0x40, 0xFF, 0x3B, 0x81], 0x40), layout.TechnologyCount);
        Assert.Equal(Displacement(lookup, [0x78, 0x11, 0x48, 0x8B, 0x81], 0x40), layout.TechnologyEntries);
        // The evaluation compares the list's count with 0, then the entry the lookup found with 4: the second is the status.
        var code = new ReadOnlySpan<byte>((void*)hasTechnology, 0x100);
        var first = code.IndexOf(new byte[] { 0x83, 0xB8 });
        Assert.Equal(0, code[first + 6]);
        var second = first + 2 + code[(first + 2)..].IndexOf(new byte[] { 0x83, 0xB8 });
        Assert.Equal(4, code[second + 6]);
        Assert.Equal(MemoryMarshal.Read<int>(code[(second + 2)..]), layout.TechnologyStatus);
        // has_idea: mov rax,[game state]; test rax,rax; jne; mov rcx,[rax+d] (the database) where the non-null state goes.
        code = new ReadOnlySpan<byte>((void*)hasIdea, 0x200);
        int i;
        for (i = 0; i < 0x1F0 && !(code[i..(i + 3)].SequenceEqual(new byte[] { 0x48, 0x8B, 0x05 }) && hasIdea + i + 7 + MemoryMarshal.Read<int>(code[(i + 3)..]) == layout.GameState); i++) { }
        Assert.True(i < 0x1F0, "has_idea does not load the game state the country lookup does");
        Assert.Equal(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x85 }, code.Slice(i + 7, 5).ToArray());
        var at = i + 16 + MemoryMarshal.Read<int>(code[(i + 12)..]);
        Assert.Equal(new byte[] { 0x48, 0x8B, 0x88 }, code.Slice(at, 3).ToArray());
        Assert.Equal(MemoryMarshal.Read<int>(code[(at + 3)..]), layout.IdeaDatabase);
    }
}
