using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A variable's name on made-up data: what its prefix adds (the country of a tag, a state, a number with its
/// fraction), the whole name in one string on the game's heap, a text's node in one of the game's hash maps, and
/// the fields as the installed game's own code shows them.
/// </summary>
public unsafe class VariableNameTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    // The fields as the installed game's code shows them.
    private static readonly VariableName.Fields F = new(0x48, 0x30, 0x30, 0x3C, 0x358, 0x2C8, 0x2D4, 0x484, 0x340, 0x310);

    private const long Ger = 0x40000000 | 'G' | ('E' << 8) | ('R' << 16);
    private const long State42 = unchecked((long)0xFFFFFFFFC0000000) | 42;

    [UnmanagedCallersOnly] private static nint Allocate(nuint size) => (nint)NativeMemory.Alloc(size);
    [UnmanagedCallersOnly] private static nint EvaluateTo424242(nint value, nint output, nint scope, nint fourth, byte fifth) { *(long*)output = 424242; return output; }

    private static uint Hash(string text)
    {
        uint hash = 0x811C9DC5;
        foreach (var c in text) hash = (hash ^ c) * 0x01000193;
        return hash;
    }

    /// <summary>A tag's three letters and a zero at <paramref name="at"/>.</summary>
    private static void PutTag(nint at, string tag)
    {
        for (var i = 0; i < 4; i++) *(byte*)(at + i) = i < tag.Length ? (byte)tag[i] : (byte)0;
    }

    /// <summary>An MSVC string at <paramref name="at"/> (32 bytes): in place up to 15 bytes, else in a block of <paramref name="heap"/> (the next free place).</summary>
    private static nint Put(nint at, string text, ref nint heap)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        if (bytes.Length <= 15) bytes.CopyTo(new Span<byte>((void*)at, bytes.Length));
        else
        {
            bytes.CopyTo(new Span<byte>((void*)heap, bytes.Length));
            *(nint*)at = heap;
            heap += bytes.Length + 16;
        }
        *(long*)(at + 0x10) = bytes.Length;
        *(long*)(at + 0x18) = bytes.Length <= 15 ? 15 : (long)bytes.Length | 15;
        return at;
    }

    private static string Read(nint output)
    {
        var size = *(long*)(output + 0x10);
        var pointer = *(ulong*)(output + 0x18) > 0xF ? *(nint*)output : output;
        return Encoding.ASCII.GetString((byte*)pointer, (int)size);
    }

    /// <summary>
    /// A tag manager whose map knows the tag GER (id 5) and resolves ids to themselves, and a game state where resolved
    /// id 5 is the sixth country (alive) with the text "GER", with 64 states of which the 42nd is there. Also the
    /// statics a name is built with.
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly nint _m = (nint)NativeMemory.AllocZeroed(0x8000);
        internal readonly nint State, Manager, Country, Slots, Heap;

        internal World()
        {
            var m = _m;
            var end = m + 0x100;
            var ger = m + 0x140;
            *(nint*)(ger + 0x08) = end;
            PutTag(ger + 0x10, "GER");
            *(long*)(ger + 0x20) = 3;
            *(long*)(ger + 0x28) = 15;
            *(int*)(ger + F.NodeId) = 5;
            var buckets = m + 0x200;
            for (var b = 0; b < 8; b++) { *(nint*)(buckets + b * 16) = end; *(nint*)(buckets + b * 16 + 8) = end; }
            *(nint*)(buckets + (Hash("GER") & 7) * 16) = ger;
            *(nint*)(buckets + (Hash("GER") & 7) * 16 + 8) = ger;
            Manager = m + 0x400;
            *(nint*)(Manager + F.Resolved) = m + 0x300;
            for (var i = 0; i < 8; i++) *(int*)(m + 0x300 + i * 4) = i;
            *(int*)(Manager + F.ResolvedCount) = 8;
            *(nint*)(Manager + F.Map + 0x08) = end;
            *(nint*)(Manager + F.Map + 0x18) = buckets;
            *(ulong*)(Manager + F.Map + 0x30) = 7;

            Country = m + 0x1000;
            *(int*)(Country + F.Alive) = 10;
            for (var i = 0; i < 8; i++) *(int*)(m + 0x1800 + i * 4) = i; // a tag's country index
            *(nint*)(m + 0x1900 + 5 * 8) = Country;                      // the sixth country
            PutTag(m + 0x1A00 + 5 * 32, "GER");
            *(long*)(m + 0x1A00 + 5 * 32 + 0x10) = 3;
            *(long*)(m + 0x1A00 + 5 * 32 + 0x18) = 15;
            *(nint*)(m + 0x1C00 + 42 * 8) = m + 0x1F00;                  // the 42nd state
            State = m + 0x2000;
            *(nint*)(State + F.TagToIndex) = m + 0x1800;
            *(int*)(State + F.TagToIndex + 0xC) = 8;
            *(nint*)(State + F.Countries) = m + 0x1900;
            *(int*)(State + F.Countries + 0xC) = 8;
            *(nint*)(State + F.TagStrings) = m + 0x1A00;
            *(int*)(State + F.TagStrings + 0xC) = 8;
            *(nint*)(State + F.States) = m + 0x1C00;
            *(int*)(State + F.States + 0xC) = 64;
            Slots = m + 0x3000;
            *(nint*)Slots = State;
            *(nint*)(Slots + 8) = Manager;
            Heap = m + 0x4000;

            VariableName.Layout = F;
            VariableName.GameStateSlot = Slots;
            VariableName.TagManagerSlot = Slots + 8;
            VariableName.Allocate = &Allocate;
            VariableName.Evaluate = &EvaluateTo424242;
        }

        internal nint IndexOfFive { get => *(nint*)(State + F.TagToIndex); }
        internal int Alive { get => *(int*)(Country + F.Alive); set => *(int*)(Country + F.Alive) = value; }
        internal nint States => *(nint*)(State + F.States);
        internal nint TagStrings => *(nint*)(State + F.TagStrings);

        /// <summary>
        /// A variable (0xC0 bytes) with the given name, whose prefix (at +0x90) is a scripted value of 0xA0 bytes and
        /// whose index is another: constants with the given numbers, or (when <paramref name="evaluate"/> is true)
        /// values the evaluation answers 424242 for.
        /// </summary>
        internal (nint Variable, nint Prefix, nint Index) ScriptedVariable(string name, long prefix, long index, bool evaluate = false)
        {
            var variable = Heap;
            var heap = Heap + 0x400;
            Put(variable + 0x70, name, ref heap);
            var value = Heap + 0x100;
            var second = Heap + 0x200;
            *(byte*)(value + 9) = evaluate ? (byte)0 : (byte)1;
            *(long*)(value + 0x40) = prefix;
            *(byte*)(second + 9) = evaluate ? (byte)0 : (byte)1;
            *(byte*)(second + 0x98) = 0;
            *(long*)(second + 0x40) = index;
            *(nint*)(variable + 0x90) = value;
            return (variable, value, second);
        }

        public void Dispose()
        {
            NativeMemory.Free((void*)_m);
            VariableName.Allocate = null;
            VariableName.Evaluate = null;
        }
    }

    [Fact]
    public void ThePrefixIsTheCountryOfTheTagAStateOrANumberWithItsFraction()
    {
        using var world = new World();
        Span<byte> text = stackalloc byte[64];
        Assert.True(VariableName.PrefixText(Ger, world.State, world.Manager, text, out var length));
        Assert.Equal("ger", Encoding.ASCII.GetString(text[..length]));
        Assert.True(VariableName.PrefixText(State42, world.State, world.Manager, text, out length));
        Assert.Equal("42", Encoding.ASCII.GetString(text[..length]));
        Assert.True(VariableName.PrefixText(350000, world.State, 0, text, out length));
        Assert.Equal("3_50000", Encoding.ASCII.GetString(text[..length]));
        Assert.True(VariableName.PrefixText(7, 0, 0, text, out length));
        Assert.Equal("0_7", Encoding.ASCII.GetString(text[..length]));
        Assert.True(VariableName.PrefixText(0, 0, 0, text, out length));
        Assert.Equal("0", Encoding.ASCII.GetString(text[..length]));

        // A tag: only three letters, known, resolved to a country that is there.
        Assert.False(VariableName.PrefixText(Ger | 0x01000000, world.State, world.Manager, text, out _));
        Assert.False(VariableName.PrefixText(0x40000000 | 'G' | ('R' << 16), world.State, world.Manager, text, out _)); // "G\0R"
        Assert.False(VariableName.PrefixText(0x40000000 | 'X' | ('E' << 8) | ('R' << 16), world.State, world.Manager, text, out _));
        Assert.False(VariableName.PrefixText(Ger, 0, world.Manager, text, out _));
        Assert.False(VariableName.PrefixText(Ger, world.State, 0, text, out _));
        var indices = world.IndexOfFive + 5 * 4;
        var saved = *(int*)indices;
        *(int*)indices = -1;
        Assert.False(VariableName.PrefixText(Ger, world.State, world.Manager, text, out _));
        *(int*)indices = 7;
        Assert.False(VariableName.PrefixText(Ger, world.State, world.Manager, text, out _));
        *(int*)indices = saved;
        world.Alive = 0;
        Assert.False(VariableName.PrefixText(Ger, world.State, world.Manager, text, out _));
        world.Alive = 10;
        var strings = world.TagStrings;
        *(nint*)(world.State + F.TagStrings) = 0;
        Assert.False(VariableName.PrefixText(Ger, world.State, world.Manager, text, out _));
        *(nint*)(world.State + F.TagStrings) = strings;
        *(long*)(strings + 5 * 32 + 0x10) = 17; // longer than a tag ever is
        Assert.False(VariableName.PrefixText(Ger, world.State, world.Manager, text, out _));
        *(long*)(strings + 5 * 32 + 0x10) = 3;

        // A state: there, and inside the array.
        Assert.False(VariableName.PrefixText(unchecked((long)0xFFFFFFFFC0000000), world.State, world.Manager, text, out _));
        Assert.False(VariableName.PrefixText(State42 + 22, world.State, world.Manager, text, out _));
        Assert.False(VariableName.PrefixText(unchecked((long)0xFFFFFFFFC0000000) | 7, world.State, world.Manager, text, out _));
        Assert.False(VariableName.PrefixText(State42, 0, world.Manager, text, out _));
        var seventh = world.States + 7 * 8;
        *(nint*)seventh = world.State;
        Assert.True(VariableName.PrefixText(unchecked((long)0xFFFFFFFFC0000000) | 7, world.State, world.Manager, text, out length));
        Assert.Equal("7", Encoding.ASCII.GetString(text[..length]));

        // A number: not negative, and no other kind.
        Assert.False(VariableName.PrefixText(-5, world.State, world.Manager, text, out _));
        Assert.False(VariableName.PrefixText(0x80000000, world.State, world.Manager, text, out _));
        Assert.False(VariableName.PrefixText(0xC0000000 | 42, world.State, world.Manager, text, out _));
        Assert.False(VariableName.PrefixText(0x10000000, world.State, world.Manager, text, out _)); // beyond a plain number's room
        Assert.True(VariableName.PrefixText(123456789, world.State, world.Manager, text, out length));
        Assert.Equal("1234_56789", Encoding.ASCII.GetString(text[..length]));
    }

    [Fact]
    public void TheNameIsTheBaseThenThePrefixThenTheIndexInOneString()
    {
        using var world = new World();
        byte* room = stackalloc byte[32];
        nint output = (nint)room;
        var (variable, prefix, index) = world.ScriptedVariable("eq@", Ger, 700000);

        Assert.True(VariableName.BuildName(variable, output, 0, index));
        Assert.Equal("eq@ger^7", Read(output));
        Assert.Equal((8L, 15L), (*(long*)(output + 0x10), *(long*)(output + 0x18))); // short: in place

        *(long*)(prefix + 0x40) = State42;
        Assert.True(VariableName.BuildName(variable, output, 0, index));
        Assert.Equal("eq@42^7", Read(output));
        *(long*)(prefix + 0x40) = 350000;
        Assert.True(VariableName.BuildName(variable, output, 0, index));
        Assert.Equal("eq@3_50000^7", Read(output));
        Assert.True(VariableName.BuildName(variable, output, 0, 0));
        Assert.Equal("eq@3_50000", Read(output));
        Assert.True(VariableName.BuildName(variable, output, 0, index));
        *(long*)(index + 0x40) = -2500000;
        Assert.True(VariableName.BuildName(variable, output, 0, index));
        Assert.Equal("eq@3_50000^-25", Read(output));
        *(long*)(index + 0x40) = -214748364800000;
        Assert.True(VariableName.BuildName(variable, output, 0, index));
        Assert.Equal("eq@3_50000^-2147483648", Read(output));
        *(byte*)(index + 0x98) = 1;
        Assert.True(VariableName.BuildName(variable, output, 0, index));
        Assert.Equal("eq@3_50000^num", Read(output));
        *(byte*)(index + 0x98) = 0;
        *(long*)(index + 0x40) = 700000;
        *(nint*)(variable + 0x90) = 0;
        Assert.True(VariableName.BuildName(variable, output, 0, index));
        Assert.Equal("eq@^7", Read(output));

        // A name that does not fit in place: one block of the heap, room for a multiple of 16 bytes.
        (variable, prefix, index) = world.ScriptedVariable("bice_late_game_equipment_array@", Ger, 0);
        *(byte*)(index + 0x98) = 1;
        Assert.True(VariableName.BuildName(variable, output, 0, index));
        Assert.Equal("bice_late_game_equipment_array@ger^num", Read(output));
        var block = *(nint*)output;
        Assert.NotEqual(output, block);
        Assert.Equal((38L, 47L), (*(long*)(output + 0x10), *(long*)(output + 0x18)));
        Assert.Equal((byte)0, ((byte*)block)[38]);
        NativeMemory.Free((void*)block);

        // Values that are not constants are evaluated.
        (variable, prefix, index) = world.ScriptedVariable("eq@", Ger, 700000, evaluate: true);
        Assert.True(VariableName.BuildName(variable, output, 0, index));
        Assert.Equal("eq@4_24242^4", Read(output));

        // The game's own function: a base too long to build on the stack, or a prefix of another kind.
        var (tooLong, _, _) = world.ScriptedVariable(new string('a', 193), 0, 0);
        Assert.False(VariableName.BuildName(tooLong, output, 0, 0));
        (variable, prefix, _) = world.ScriptedVariable("eq@", -1, 0);
        Assert.False(VariableName.BuildName(variable, output, 0, 0));
    }

    [Fact]
    public void AHashMapFindsItsTextsNode()
    {
        using var world = new World();
        Assert.Equal(0, VariableName.Find(0, "GER"u8));
        Span<byte> empty = stackalloc byte[64];
        empty.Clear();
        fixed (byte* at = empty) Assert.Equal(0, VariableName.Find((nint)at, "GER"u8));
        var map = world.Manager + F.Map;
        var ger = *(nint*)(*(nint*)(map + 0x18) + (Hash("GER") & 7) * 16);
        Assert.Equal(5, *(int*)(ger + F.NodeId));
        Assert.Equal(ger, VariableName.Find(map, "GER"u8));
        Assert.Equal(0, VariableName.Find(map, "GE"u8));
        Assert.Equal(0, VariableName.Find(map, "XXX"u8));

        // A chain: the bucket starts with another text of the same length, then ours.
        var end = *(nint*)(map + 0x08);
        var sov = world.Heap;
        *(nint*)(sov + 0x08) = ger;
        PutTag(sov + 0x10, "SOV");
        *(long*)(sov + 0x20) = 3;
        *(long*)(sov + 0x28) = 15;
        var bucket = *(nint*)(map + 0x18) + (Hash("GER") & 7) * 16;
        *(nint*)(bucket + 8) = sov;
        Assert.Equal(ger, VariableName.Find(map, "GER"u8));
        *(nint*)(sov + 0x08) = end; // the chain ends early: ours is unreachable
        Assert.Equal(0, VariableName.Find(map, "GER"u8));
    }

    [Fact]
    public void AStringIsInPlaceUpTo15BytesElseOneBlockOfTheHeap()
    {
        byte* room = stackalloc byte[32];
        nint output = (nint)room;
        Assert.True(VariableName.Construct(output, "abc"u8, &Allocate));
        Assert.Equal("abc", Read(output));
        Assert.True(VariableName.Construct(output, "123456789012345"u8, null));
        Assert.Equal("123456789012345", Read(output));
        Assert.True(VariableName.Construct(output, "1234567890123456"u8, &Allocate));
        Assert.Equal((16L, 31L), (*(long*)(output + 0x10), *(long*)(output + 0x18)));
        NativeMemory.Free((void*)*(nint*)output);
        Assert.True(VariableName.Construct(output, Encoding.ASCII.GetBytes(new string('a', 3999)), &Allocate));
        NativeMemory.Free((void*)*(nint*)output);
        Assert.False(VariableName.Construct(output, Encoding.ASCII.GetBytes(new string('a', 4000)), &Allocate));
        Assert.False(VariableName.Construct(output, Encoding.ASCII.GetBytes(new string('a', 16)), null));
    }

    [Fact]
    public void TheFieldsAreTheOnesTheGamesOwnCodeUses()
    {
        var image = Game.Value;
        nint Find(string pattern) => image.FindAll(pattern)[0];
        var build = Find(Performance.Signatures.VariableNameBuild);
        Assert.Equal(build, image.Function(build).Begin);
        // The game state's slot and the tag manager's slot, the way the triggers' layout reads them.
        var gameStateSlot = Rip(image.Function(Find(Performance.Signatures.CountryOfTag)).Begin, [0x48, 0x8B, 0x3D], 0x140);
        var countryTagsSlot = Rip(Find(Performance.Signatures.TagFromText), [0x48, 0x8B, 0x0D], 0x20);

        var fields = VariableName.Read(build, Find(Performance.Signatures.ScriptedValue), Find(Performance.Signatures.OperatorNew), gameStateSlot, countryTagsSlot);
        Assert.Equal(F, fields);
        Assert.True(image.InData(gameStateSlot, 8) && image.InData(countryTagsSlot, 8), "the game state's and the tag manager's slots are not in the game's data");

        nint Rip(nint at, byte[] opcode, int within)
        {
            var code = new ReadOnlySpan<byte>((void*)at, within);
            for (var i = 0; i + opcode.Length + 4 <= code.Length; i++)
                if (code.Slice(i, opcode.Length).SequenceEqual(opcode)) return at + i + opcode.Length + 4 + MemoryMarshal.Read<int>(code[(i + opcode.Length)..]);
            return 0;
        }
    }
}
