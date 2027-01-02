using System.Globalization;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A variable's name is its own text, then what its prefix evaluates to (a country's tag in lower case, a state's
/// number, or a number with its fraction after an underscore), then a caret and its index or "num". The game makes
/// a string for every part, a variant and two scope objects, and appends them one by one; here the name is written
/// on the stack and goes into the result once, on the game's heap. A base longer than 192 bytes, a prefix that is
/// none of the three, or a tag whose country is not there (the game searches on for it then) goes to the game's own
/// function.
/// </summary>
internal sealed unsafe class VariableName
{
    [Function(CallingConventions.Microsoft)] internal delegate nint BuildFn(nint variable, nint output, nint scope, nint index);

    /// <summary>
    /// The fields the name is built with, each read from the game's own code: in the tag manager the map from a tag's
    /// text to its node (the id in it), and the table that resolves an id (its count beside it); in the game state the
    /// tag strings, the states, the table from a tag to its country's index and the countries (each count beside it);
    /// and what says a country is there.
    /// </summary>
    internal readonly record struct Fields(int Map, int NodeId, int Resolved, int ResolvedCount, int TagStrings, int States, int StateCount, int Alive,
        int TagToIndex, int Countries);

    // A scripted value: whether it is a constant (+9) and its number (+0x40); a variable's name (+0x70, its length +0x80) and prefix (+0x90); the "num" index (+0x98).
    private const int Constant = 9, Number = 0x40, Name = 0x70, NameLength = 0x80, Prefix = 0x90, IsNum = 0x98;
    private const int LongestFast = 192, LongestBuilt = 4000, StringSize = 32;

    private static JitLayout _game = null!;
    /// <summary>The slots holding the game state and the tag manager, as the triggers see them.</summary>
    internal static nint GameStateSlot, TagManagerSlot;
    internal static Fields Layout;
    internal static delegate* unmanaged<nuint, nint> Allocate;
    internal static delegate* unmanaged<nint, nint, nint, nint, byte, nint> Evaluate;
    private IHook<BuildFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the variables' names", () =>
    {
        _game = TriggerJit.Game ?? JitLayout.Resolve();
        var build = Sig.Find(Signatures.VariableNameBuild);
        var evaluate = Sig.Find(Signatures.ScriptedValue);
        var allocate = Sig.Find(Signatures.OperatorNew);
        Layout = Read(build, evaluate, allocate, GameStateSlot = _game.GameState, TagManagerSlot = _game.CountryTags);
        Evaluate = (delegate* unmanaged<nint, nint, nint, nint, byte, nint>)evaluate;
        Allocate = (delegate* unmanaged<nuint, nint>)allocate;
        _hook = Patches.Hook<BuildFn>(build, Build);
    });

    /// <summary>
    /// The fields as the game's own code uses them: its function evaluates the prefix and the index, and takes a tag's
    /// text from the game state; the conversion of the evaluated prefix (called at +0x90) makes a tag of its text and
    /// resolves it, through the tag manager's map and table, and asks for the resolved tag's country (the tag table
    /// and the countries it looks in); the string copy the function starts with allocates through operator new. Throws
    /// when the game's code is not shaped that way.
    /// </summary>
    internal static Fields Read(nint build, nint evaluate, nint allocate, nint gameState, nint countryTags)
    {
        static nint Callee(nint at, int offset)
        {
            if (*(byte*)(at + offset) != 0xE8) throw new InvalidOperationException($"the game's code does not call at +{offset:X}");
            return at + offset + 5 + *(int*)(at + offset + 1);
        }
        static void Expect(byte* at, int offset, byte[] opcode)
        {
            for (var i = 0; i < opcode.Length; i++)
                if (at[offset + i] != opcode[i]) throw new InvalidOperationException($"the game's code at +{offset:X} is not {Convert.ToHexString(opcode)}");
        }
        static int Displacement(nint at, int offset, params byte[] opcode)
        {
            Expect((byte*)at, offset, opcode);
            return *(int*)(at + offset + opcode.Length);
        }
        static int Small(nint at, int offset, params byte[] opcode)
        {
            Expect((byte*)at, offset, opcode);
            return *(sbyte*)(at + offset + opcode.Length);
        }
        static nint Address(nint at, int offset, params byte[] opcode)
        {
            Expect((byte*)at, offset, opcode);
            return at + offset + opcode.Length + 4 + *(int*)(at + offset + opcode.Length);
        }

        if (Callee(build, 0x84) != evaluate || Callee(build, 0x39F) != evaluate || Callee(Callee(build, 0x3E), 0xCE) != allocate)
            throw new InvalidOperationException("the game's BuildVariableName does not evaluate its parts and copy its name as expected");
        var convert = Callee(build, 0x90);
        var tagText = Callee(convert, 0x410);
        var idOfText = Callee(tagText, 0x1E);
        var resolve = Callee(convert, 0x474);
        var resolvedOfId = Callee(resolve, 0x3C);
        var country = Callee(resolve, 0x5A);
        var strings = Callee(build, 0xA3);
        if (Address(strings, 0xB3, 0x48, 0x8B, 0x0D) != gameState || Address(tagText, 0x12, 0x48, 0x8B, 0x0D) != countryTags)
            throw new InvalidOperationException("the variable's name does not use the game state and the tag manager the triggers do");
        var layout = new Fields(
            Small(idOfText, 0x50, 0x48, 0x8D, 0x4B), Small(idOfText, 0x6C, 0x8B, 0x40), Small(resolvedOfId, 0x12, 0x48, 0x8B, 0x41), Small(resolvedOfId, 0xD, 0x3B, 0x51),
            Displacement(strings, 0xC1, 0x48, 0x03, 0x81), Displacement(convert, 0x1B8, 0x48, 0x8B, 0x80), Displacement(convert, 0x1AC, 0x3B, 0xB0),
            Displacement(resolve, 0x5F, 0x83, 0xB8), Displacement(Callee(country, 0x10A), 0xB8, 0x48, 0x8B, 0x81), Displacement(country, 0x117, 0x48, 0x8B, 0x87));
        if (layout.Map is < 0x20 or > 0x200 || layout.NodeId is < 0x10 or > 0x60 || layout.Resolved is < 0x20 or > 0x60 || layout.ResolvedCount != layout.Resolved + 0xC
            || layout.TagStrings < 0x100 || layout.States < 0x100 || layout.StateCount != layout.States + 0xC || layout.Alive is < 0x100 or > 0x1000
            || layout.TagToIndex is < 0x100 or > 0x2000 || layout.Countries is < 0x100 or > 0x2000)
            throw new InvalidOperationException("the variable name's fields are not where they were expected");
        return layout;
    }

    private nint Build(nint variable, nint output, nint scope, nint index) =>
        BuildName(variable, output, scope, index) ? output : _hook!.OriginalFunction(variable, output, scope, index);

    /// <summary>
    /// The whole name in one string in <paramref name="output"/>: false when the game's own function has to say (a base
    /// longer than 192 bytes, a prefix that is none of the three, or a name of 4000 bytes or more). The game state
    /// and the tag manager come through <see cref="Layout"/> and the statics.
    /// </summary>
    internal static bool BuildName(nint variable, nint output, nint scope, nint index)
    {
        var length = *(ulong*)(variable + NameLength);
        if (length > LongestFast) return false;
        var buffer = stackalloc byte[256];
        var name = new Span<byte>(buffer, 256);
        var position = (int)length;
        if (position != 0) new ReadOnlySpan<byte>((void*)Text(variable + Name), position).CopyTo(name);
        var prefix = *(nint*)(variable + Prefix);
        var prefixLength = 0;
        // The prefix goes right after the base, with the last 32 bytes of the buffer kept for the index.
        if (prefix != 0 && !TryPrefix(prefix, scope, name[position..^32], out prefixLength)) return false;
        position += prefixLength;
        if (index != 0)
        {
            name[position++] = (byte)'^';
            if (*(byte*)(index + IsNum) != 0)
            {
                name[position++] = (byte)'n';
                name[position++] = (byte)'u';
                name[position++] = (byte)'m';
            }
            else position += Write(name[position..], (int)(Value(index, scope) / 100000));
        }
        return Construct(output, name[..position], Allocate);
    }

    /// <summary>A scripted value's number: its constant, or what it evaluates to under the scope.</summary>
    private static long Value(nint value, nint scope)
    {
        if (*(byte*)(value + Constant) != 0) return *(long*)(value + Number);
        long number = 0;
        Evaluate(value, (nint)(&number), scope, 0, 0);
        return number;
    }

    private static bool TryPrefix(nint prefix, nint scope, Span<byte> destination, out int length)
    {
        if (destination.Length < 24) { length = 0; return false; }
        return PrefixText(Value(prefix, scope), GameStateSlot != 0 ? *(nint*)GameStateSlot : 0, TagManagerSlot != 0 ? *(nint*)TagManagerSlot : 0,
            destination, out length);
    }

    /// <summary>
    /// What a prefix's value adds to the name: the lower-case text of the country a tag resolves to (only while that
    /// country is there: the game searches on otherwise, and says it itself), a state's number, or a number as
    /// whole_fraction where the fraction is left out when zero. False for anything else, or without the game state
    /// and the tag manager where they are needed.
    /// </summary>
    internal static bool PrefixText(long value, nint gameState, nint tagManager, Span<byte> destination, out int length)
    {
        length = 0;
        var kind = (ulong)value & 0xFFFFFFFFF0000000;
        var layout = Layout;
        if (kind == 0x40000000)
        {
            if (tagManager == 0 || gameState == 0) return false;
            var tag = (uint)value & 0x0FFFFFFF;
            if ((tag & 0x0F000000) != 0) return false;
            Span<byte> letters = stackalloc byte[4];
            letters[0] = (byte)tag;
            letters[1] = (byte)(tag >> 8);
            letters[2] = (byte)(tag >> 16);
            var count = 0;
            while (count < 3 && letters[count] != 0) count++;
            if (count == 0 || (count < 3 && (tag >> (count * 8)) != 0)) return false;
            var node = Find(tagManager + layout.Map, letters[..count]);
            if (node == 0) return false;
            var id = *(int*)(node + layout.NodeId);
            var table = *(nint*)(tagManager + layout.Resolved);
            if (table == 0 || id <= 0 || id >= *(int*)(tagManager + layout.ResolvedCount)) return false;
            var resolved = *(int*)(table + id * 4L);
            if (resolved <= 0) return false;
            var indices = *(nint*)(gameState + layout.TagToIndex);
            var countries = *(nint*)(gameState + layout.Countries);
            var indexCount = *(int*)(gameState + layout.TagToIndex + 0xC);
            var stringCount = *(int*)(gameState + layout.TagStrings + 0xC);
            if (indices == 0 || countries == 0 || resolved >= indexCount || resolved >= stringCount) return false;
            var countryIndex = *(int*)(indices + resolved * 4L);
            if (countryIndex < 0 || countryIndex >= *(int*)(gameState + layout.Countries + 0xC)) return false;
            var country = *(nint*)(countries + countryIndex * 8L);
            if (country == 0 || *(int*)(country + layout.Alive) <= 0) return false;
            var strings = *(nint*)(gameState + layout.TagStrings);
            if (strings == 0) return false;
            var entry = strings + resolved * StringSize;
            var size = (long)*(ulong*)(entry + 0x10);
            if (size == 0 || size > 16 || size > destination.Length) return false;
            var text = Text(entry);
            if (text == 0) return false;
            for (var i = 0; i < size; i++)
            {
                var c = ((byte*)text)[i];
                destination[i] = (byte)(c is >= (byte)'A' and <= (byte)'Z' ? c | 0x20 : c);
            }
            length = (int)size;
            return true;
        }
        if (kind == 0xFFFFFFFFC0000000)
        {
            if (gameState == 0) return false;
            var id = (int)(value & 0x0FFFFFFF);
            var states = *(nint*)(gameState + layout.States);
            if (states == 0 || id < 1 || id >= *(int*)(gameState + layout.StateCount) || *(nint*)(states + id * 8L) == 0) return false;
            length = Write(destination, id);
            return true;
        }
        if (value >= 0 && kind == 0)
        {
            var whole = value / 100000;
            var written = Write(destination, (uint)whole);
            var fraction = (int)(value - whole * 100000);
            if (fraction != 0)
            {
                destination[written++] = (byte)'_';
                written += Write(destination[written..], (uint)fraction);
            }
            length = written;
            return true;
        }
        return false;
    }

    /// <summary>
    /// A text's node in one of the game's hash maps (an MSVC unordered_map keyed by strings): the bucket by the text's
    /// FNV-1a hash, then along its chain. 0 when the map is empty or has no such text.
    /// </summary>
    internal static nint Find(nint map, ReadOnlySpan<byte> text)
    {
        if (map == 0) return 0;
        var buckets = *(nint*)(map + 0x18);
        if (buckets == 0) return 0;
        var end = *(nint*)(map + 0x08);
        var hash = 0x811C9DC5u;
        foreach (var b in text) hash = (hash ^ b) * 0x01000193u;
        var bucket = buckets + (long)(hash & *(ulong*)(map + 0x30)) * 16;
        var node = *(nint*)(bucket + 0x08);
        if (node == 0 || node == end) return 0;
        var last = *(nint*)bucket;
        for (; ; )
        {
            var size = *(ulong*)(node + 0x20);
            if (size == (ulong)text.Length)
            {
                if (text.Length == 0) return node;
                var key = Text(node + 0x10);
                if (key != 0 && new ReadOnlySpan<byte>((void*)key, text.Length).SequenceEqual(text)) return node;
            }
            if (node == last) return 0;
            node = *(nint*)(node + 0x08);
            if (node == 0 || node == end) return 0;
        }
    }

    /// <summary>
    /// An MSVC string of <paramref name="text"/> in <paramref name="output"/>: in place up to 15 bytes, otherwise one
    /// block of the game's heap with room for a multiple of 16 bytes. False from 4000 bytes on (the game's heap
    /// aligns big blocks differently), or when there is no room.
    /// </summary>
    internal static bool Construct(nint output, ReadOnlySpan<byte> text, delegate* unmanaged<nuint, nint> allocate)
    {
        var target = (byte*)output;
        if (text.Length <= 15)
        {
            text.CopyTo(new Span<byte>(target, text.Length));
            target[text.Length] = 0;
            *(long*)(target + 0x10) = text.Length;
            *(long*)(target + 0x18) = 15;
            return true;
        }
        if (text.Length >= LongestBuilt || allocate == null) return false;
        var capacity = text.Length | 15;
        var block = allocate((nuint)(capacity + 1));
        if (block == 0) return false;
        text.CopyTo(new Span<byte>((void*)block, text.Length));
        ((byte*)block)[text.Length] = 0;
        *(nint*)target = block;
        *(long*)(target + 0x10) = text.Length;
        *(long*)(target + 0x18) = capacity;
        return true;
    }

    /// <summary>Where a 32-byte MSVC string's bytes are: its own when short, else the block it points to.</summary>
    private static nint Text(nint text) => *(ulong*)(text + 0x18) > 0xF ? *(nint*)text : text;

    /// <summary>A number in decimal (a minus sign when negative), the way the game's writes it; how many bytes were written.</summary>
    internal static int Write(Span<byte> destination, int number) =>
        number.TryFormat(destination, out var written, default, CultureInfo.InvariantCulture) ? written : 0;

    private static int Write(Span<byte> destination, uint number) =>
        number.TryFormat(destination, out var written, default, CultureInfo.InvariantCulture) ? written : 0;
}
