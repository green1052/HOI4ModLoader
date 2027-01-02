using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The country tag match on paper: the entry found by its tag or by its country's index, a scope made only where it is read, a tag without a variable resolved without one, nothing when none matches.</summary>
public class CountryTagMatchTests
{
    [Fact]
    public unsafe void TheEntryIsFoundByTagOrByIndexWithAScopeMadeOnlyWhereItIsRead()
    {
        fixed (byte* memory = new byte[0x1000])
        {
            byte* self = memory;
            var entries = memory + 0x600;
            *(byte**)(self + 0x4A8) = entries;
            var count = 4;
            *(int*)(self + 0x4B4) = count;
            var variable = (nuint)(memory + 0x500); // the second entry's variable, holding the tag 0xAA
            *(uint*)variable = 0xAA;
            *(int*)(entries + 0x198) = 5; // a static tag, no variable: resolved without a scope
            *(nint*)(entries + 0x220 + 0x1A0) = (nint)variable; // a variable: a scope made
            *(int*)(entries + 2 * 0x220 + 0xD0) = 1; // a dynamic tag: a scope made, evaluated
            *(uint*)(entries + 2 * 0x220 + 0xD8) = 9; // what the evaluation finds (the fake reads +0x10 of its object)
            // the fourth entry: no tag, no variable, no kind: resolved to 0

            var lines = new List<string>();
            nint scope = 0;
            var game = new CountryTagMatch.Callees(
                made => { lines.Add("ctor"); scope = made; return made; },
                made => lines.Add($"dtor {(ulong)made:X}"),
                (source, result, made, flag) => { *result = *(uint*)(source + 0x10); lines.Add($"eval scope {(ulong)made:X}"); return (nint)result; },
                (tagObject, result, made, flag) =>
                {
                    var variable2 = *(nint*)(tagObject + 8);
                    var tag = *(uint*)tagObject;
                    var value = variable2 != 0 ? *(uint*)variable2 : tag;
                    *result = value;
                    lines.Add($"resolve {*result} scope {(ulong)made:X}");
                    return (nint)result;
                },
                tag => *tag == 0xAA ? 7u : 99u);

            Assert.Equal((nint)entries, (nint)CountryTagMatch.Find(self, 5, 3, game)); // the first entry's static tag: one resolution, no scope
            Assert.Equal(["resolve 5 scope 0"], lines);
            lines.Clear();
            Assert.Equal((nint)entries + 0x220, (nint)CountryTagMatch.Find(self, 0xAA, 0, game)); // the second entry's variable: the first resolved on the way
            Assert.Equal(4, lines.Count);
            Assert.Equal("resolve 5 scope 0", lines[0]);
            Assert.Equal("ctor", lines[1]);
            Assert.Equal($"resolve 170 scope {(ulong)scope:X}", lines[2]);
            Assert.Equal($"dtor {(ulong)scope:X}", lines[3]);
            lines.Clear();
            Assert.Equal((nint)entries + 0x220, (nint)CountryTagMatch.Find(self, 123, 7, game)); // another tag, the same country: by the index
            lines.Clear();
            Assert.Equal((nint)entries + 3 * 0x220, (nint)CountryTagMatch.Find(self, 0, 7, game)); // the tag 0 matches the entry without one, the index asked only of tags not 0
            Assert.Equal(["resolve 5 scope 0", "ctor", $"resolve 170 scope {(ulong)scope:X}", $"dtor {(ulong)scope:X}", "ctor", $"eval scope {(ulong)scope:X}", $"dtor {(ulong)scope:X}", "resolve 0 scope 0"], lines);
            lines.Clear();
            Assert.Equal((nint)entries + 2 * 0x220, (nint)CountryTagMatch.Find(self, 9, 0, game)); // the dynamic tag, evaluated in a scope
            Assert.Equal($"eval scope {(ulong)scope:X}", lines[5]);
            lines.Clear();
            Assert.Equal(0, (nint)CountryTagMatch.Find(self, 123, 1, game)); // nothing matches
            *(int*)(self + 0x4B4) = 0;
            Assert.Equal(0, (nint)CountryTagMatch.Find(self, 5, 3, game));
            *(int*)(self + 0x4B4) = -1;
            Assert.Equal(0, (nint)CountryTagMatch.Find(self, 5, 3, game));
        }
    }
}
