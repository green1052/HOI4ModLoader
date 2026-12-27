using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The lexer's token strings on paper: an entry is taken from the table without the lock while nobody grows it and no writer holds the lock.</summary>
public class TokenStringTests
{
    [Fact]
    public unsafe void TheEntryIsReadWithoutTheLockWhileNobodyGrowsAndTheGameIsAskedOtherwise()
    {
        var data = stackalloc byte[0x18]; // the initialised byte at +0, the last index at +4, the lock at +8 (its writer count at +4 of it), the table at +0x10
        var entries = stackalloc byte[3 * 32];
        *(byte*)data = 1;
        *(int*)(data + 4) = 2;
        *(nint*)(data + 0x10) = (nint)entries;
        var initialised = (nint)data;
        var most = (nint)(data + 4);
        var book = (nint)(data + 8);
        var table = (nint)(data + 0x10);
        var empty = (nint)0x12340000;
        long version = 4;
        var asked = 0;
        TokenString.OriginalFn original = i => { asked++; return (nint)(0x900000 + i); };

        Assert.Equal((nint)entries + 32, TokenString.Read(1, initialised, most, empty, book, table, ref version, original));
        Assert.Equal((nint)entries, TokenString.Read(0, initialised, most, empty, book, table, ref version, original));
        Assert.Equal(0, asked);
        Assert.Equal(empty, TokenString.Read(3, initialised, most, empty, book, table, ref version, original)); // past the last
        Assert.Equal((nint)entries + 64, TokenString.Read(2, initialised, most, empty, book, table, ref version, original)); // the last itself
        Assert.Equal(0, asked);

        version = 5; // somebody grows the table
        Assert.Equal((nint)0x900001, TokenString.Read(1, initialised, most, empty, book, table, ref version, original));
        version = 6;
        *(int*)(book + 4) = 1; // a writer holds the lock
        Assert.Equal((nint)0x900001, TokenString.Read(1, initialised, most, empty, book, table, ref version, original));
        Assert.Equal(2, asked);
        *(int*)(book + 4) = 0;
        Assert.Equal((nint)entries + 32, TokenString.Read(1, initialised, most, empty, book, table, ref version, original));

        *(byte*)initialised = 0; // the table is not set up
        Assert.Equal((nint)0x900001, TokenString.Read(1, initialised, most, empty, book, table, ref version, original));
        Assert.Equal(3, asked);
    }
}
