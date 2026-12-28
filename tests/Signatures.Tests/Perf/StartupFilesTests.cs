using System.Runtime.InteropServices;
using System.Text;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The loading file table on paper: which paths it keeps, how it answers from a folder's listing, a missing folder
/// and a missing parent, what the read hint makes of a call, and what the installed exe imports of the three
/// functions.
/// </summary>
public unsafe partial class StartupFilesTests
{
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint LoadLibraryExW(string path, nint file, uint flags);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FreeLibrary(nint module);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FindClose(nint handle);

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    // ---- paths ----

    [Fact]
    public void APathIsKnownWithBackslashesAndSmallLetters()
    {
        Assert.Equal(@"gfx\map\terrain\"u8.ToArray(), VfsCache.NormalizePath(@"GFX//Map\Terrain/"u8));
        Assert.Equal(@"c:\hearts of iron iv\"u8.ToArray(), VfsCache.NormalizePath(@"C:\HEARTS OF IRON IV\"u8));
        Assert.Empty(VfsCache.NormalizePath([]));
        Assert.InRange(VfsCache.ShardOf(Utf8(@"c:\game\common\units")), 0, 63);
    }

    [Fact]
    public void TheGameFolderAndTheMarkersAreThePolicy()
    {
        var policy = VfsCache.ForGame(@"C:\Games\Hearts of Iron IV");
        Assert.Equal("c:\\games\\hearts of iron iv\\"u8.ToArray(), policy.GameDir);
        Assert.Equal("\\workshop\\content\\394360\\"u8.ToArray(), policy.Workshop);
        Assert.Equal("\\hearts of iron iv\\mod\\"u8.ToArray(), policy.UserMod);
        Assert.Equal("\\hearts of iron iv\\"u8.ToArray(), policy.UserRoot);
        Assert.True(policy.ReadonlyDds);
    }

    [Fact]
    public void AWindowsPathIsReadAsPlainAscii()
    {
        Span<byte> into = stackalloc byte[1000];
        fixed (char* p = "C:\\Games\\a.txt", k = "C:\\Games\\\uAC00\uAE00.txt", t = "C:\\Games\ta.txt", thousandText = new string('a', 1000), tooManyText = new string('a', 1001))
        {
            var plain = (ushort*)p; var korean = (ushort*)k; var tab = (ushort*)t; var thousand = (ushort*)thousandText; var tooMany = (ushort*)tooManyText;
            Assert.True(VfsCache.Ascii(plain, into, out var length));
            Assert.Equal("C:\\Games\\a.txt", Encoding.ASCII.GetString(into[..length]));
            Assert.False(VfsCache.Ascii(korean, into, out _)); // outside ASCII
            Assert.False(VfsCache.Ascii(tab, into, out _)); // a control character
            Assert.True(VfsCache.Ascii(thousand, into, out length)); // 1000 characters: the most
            Assert.Equal(1000, length);
            Assert.False(VfsCache.Ascii(tooMany, into, out _)); // 1001
            Assert.True(VfsCache.Ascii(plain + 14, into, out length)); // nothing: the end of the string
            Assert.Equal(0, length);
        }
    }

    [Theory]
    [InlineData("C:\\Users\\x\\Documents\\Paradox Interactive\\HOI4\\save games\\a.hoi4", true)]
    [InlineData("C:\\SAVE GAMES/a.hoi4", true)]
    [InlineData("C:\\save games", true)]
    [InlineData("C:\\save games\\", true)]
    [InlineData("C:\\saves games\\a", false)]
    [InlineData("C:\\asave games\\a", false)]
    [InlineData("C:\\x.save games", false)]
    public void TheSaveGamesFolderIsNamedAsAWholeFolder(string path, bool expected)
    {
        var text = path;
        fixed (char* p = text) Assert.Equal(expected, VfsCache.MentionsSaves((ushort*)p));
        Assert.False(VfsCache.MentionsSaves(null));
    }

    // ---- which paths the table keeps ----

    private static VfsCache Table()
    {
        var cache = new VfsCache();
        cache.Keep(new(Utf8(@"c:\game\"), Utf8(@"\workshop\content\394360\"), Utf8(@"\hearts of iron iv\mod\"), Utf8(@"\hearts of iron iv\"), ReadonlyDds: true));
        return cache;
    }

    private static VfsCache Under(string gameDir)
    {
        var cache = new VfsCache();
        cache.Keep(new(Utf8(gameDir), [], [], [], ReadonlyDds: true));
        return cache;
    }

    private static bool Keeps(VfsCache cache, string path) => cache.Keeps(Utf8(path));

    [Theory]
    [InlineData(@"c:\game\common\units\a.txt", true)]
    [InlineData(@"C:\GAME\Common\Units\A.TXT", true)]            // whatever its case
    [InlineData(@"c:/game/gfx/models/m.dds", true)]              // a readonly texture
    [InlineData(@"c:\game\common\.hidden", true)]                // a dot in a name is a name
    [InlineData(@"c:\game\common\a..b", true)]
    [InlineData(@"c:\steam\steamapps\workshop\content\394360\123\common\a.txt", true)] // the workshop's marker
    [InlineData(@"c:\users\x\documents\paradox interactive\hearts of iron iv\mod\m\common\a.txt", true)] // the user's mods
    [InlineData(@"c:\users\x\documents\paradox interactive\hearts of iron iv\interface\a.txt", true)]    // the user's game files
    [InlineData(@"c:\game\logs\game.log", false)]                // a folder the game writes in, and a file type it writes
    [InlineData(@"c:\game\common\a.log", false)]
    [InlineData(@"c:\game\save games\a.hoi4", false)]
    [InlineData(@"c:\game\common\a.hoi4", false)]
    [InlineData(@"c:\game\dlc_load.json", false)]                // a file the game rewrites, by name or by type
    [InlineData(@"c:\game\common\a.json", false)]
    [InlineData(@"c:\game\common\settings.txt", false)]
    [InlineData(@"c:\game\common\continue_game.json", false)]
    [InlineData(@"c:\game\cache\a.txt", false)]
    [InlineData(@"c:\other\common\a.txt", false)]                // outside the game, the workshop and the user folder
    [InlineData(@"c:\users\x\documents\paradox interactive\hearts of iron iv\logs\a.txt", false)]
    [InlineData(@"game\common\a.txt", false)]                    // relative
    [InlineData(@"c:a", false)]                                 // a drive without its root
    [InlineData(@"c:\game\a?b.txt", false)]                     // a wildcard
    [InlineData(@"c:\game\common\..\a.txt", false)]              // up a folder
    [InlineData(@"c:\game\common\a.", false)]                    // ends in a dot
    [InlineData(@"c:\game\common\a ", false)]                    // ends in a space
    [InlineData(@"c:\game", false)]                             // a bare folder
    [InlineData(@"c:\", false)]
    public void OnlyTheGamesTheWorkshopsAndTheUsersGameFilesAreKept(string path, bool expected) => Assert.Equal(expected, Keeps(Table(), path));

    [Fact]
    public void AnEmptyGameFolderKeepsNothingOfTheGame()
    {
        var cache = new VfsCache();
        cache.Keep(new([], [], [], [], false));
        Assert.False(Keeps(cache, @"c:\game\common\a.txt"));
    }

    // ---- the table on the disk ----

    private static string Tree()
    {
        var root = Path.Combine(Path.GetTempPath(), "hoi4 perf vfs " + Guid.NewGuid().ToString("N")).ToLowerInvariant();
        Directory.CreateDirectory(Path.Combine(root, "g", "common", "sub"));
        Directory.CreateDirectory(Path.Combine(root, "g", "Empty"));
        Directory.CreateDirectory(Path.Combine(root, "elsewhere"));
        File.WriteAllText(Path.Combine(root, "g", "common", "x.txt"), "hello"); // 5 bytes
        File.WriteAllText(Path.Combine(root, "g", "common", "UPPER.TXT"), "up!"); // 3 bytes
        File.WriteAllText(Path.Combine(root, "elsewhere", "a.txt"), "x");
        return root;
    }

    private static long Written(byte* information) => (long)((*(ulong*)(information + 20) - 116444736000000000UL) / 10000000UL);
    private static ulong Size(byte* information) => (ulong)*(uint*)(information + 28) << 32 | *(uint*)(information + 32);

    [Fact]
    public void AListedFolderAnswersItsFilesAndTheirAbsence()
    {
        var root = Tree();
        try
        {
            var cache = Under(root + @"\g\");
            Span<byte> information = stackalloc byte[36];
            fixed (byte* at = information)
            {
                Assert.True(cache.TryAttributes(Utf8(root + @"\g\common\x.txt"), at, out var error));
                Assert.Equal(0u, error);
                Assert.Equal(5UL, Size(at));
                Assert.InRange(Written(at) - new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(root, "g", "common", "x.txt"))).ToUnixTimeSeconds(), -2, 2);

                Assert.True(cache.TryAttributes(Utf8(root + @"\G\COMMON\X.TXT"), at, out error)); // whatever its case
                Assert.Equal(0u, error);
                Assert.True(cache.TryAttributes(Utf8(root + @"\g\common\upper.txt"), at, out error));
                Assert.Equal(3UL, Size(at));
                Assert.True(cache.TryAttributes(Utf8(root + @"\g\common\sub"), at, out error)); // a folder of it: no size, the folder bit
                Assert.Equal(0u, error);
                Assert.Equal(0UL, Size(at));
                Assert.NotEqual(0u, *(uint*)at & 0x10);

                Assert.True(cache.TryAttributes(Utf8(root + @"\g\common\no.txt"), at, out error)); // not in a listed folder: known
                Assert.Equal(2u, error);
                Assert.True(cache.TryAttributes(Utf8(root + @"\g\nodir\a.txt"), at, out error)); // its folder is not there
                Assert.Equal(3u, error);
                Assert.True(cache.TryAttributes(Utf8(root + @"\g\nodir\b.txt"), at, out error)); // the second one from the kept missing folder
                Assert.Equal(3u, error);
                Assert.True(cache.TryAttributes(Utf8(root + @"\g\common\sub\no.txt"), at, out error)); // a listed folder with the folder below it: that one is listed
                Assert.Equal(2u, error);
                Assert.True(cache.TryAttributes(Utf8(root + @"\g\common\sub2\no.txt"), at, out error)); // a listed folder without the folder below it
                Assert.Equal(3u, error);
                Assert.True(cache.TryAttributes(Utf8(root + @"\g\empty\a.txt"), at, out error)); // an empty folder knows its files are missing
                Assert.Equal(2u, error);
            }
            Assert.False(cache.TryAttributes(Utf8(root + @"\elsewhere\a.txt"), (byte*)0, out _)); // nothing of the table's: the disk is asked
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void AMissingFolderAnswersAFolderListingToo()
    {
        var root = Tree();
        try
        {
            var cache = Under(root + @"\g\");
            fixed (char* m = root + @"\g\nodir\*", p = root + @"\g\common\*", o = root + @"\elsewhere\*", s = root + @"\g\nodir//\*", r = "c:\\*", n = root + @"\g\common\x.txt")
            {
                var missing = (ushort*)m; var present = (ushort*)p; var outside = (ushort*)o; var slashes = (ushort*)s; var rooted = (ushort*)r; var notAListing = (ushort*)n;
                Assert.True(cache.KnownMissingFolder(missing, out var error));
                Assert.Equal(3u, error);
                Assert.True(cache.KnownMissingFolder(slashes, out _));
                Assert.False(cache.KnownMissingFolder(present, out _));
                Assert.False(cache.KnownMissingFolder(outside, out _)); // not the table's
                Assert.False(cache.KnownMissingFolder(rooted, out _)); // c:\*: no folder in it
                Assert.False(cache.KnownMissingFolder(notAListing, out _)); // not a listing
            }
            fixed (char* p = root + @"\g\common\x.txt", m = root + @"\g\common\no.txt", g = root + @"\g\nodir\a.txt", o = root + @"\elsewhere\a.txt", k = root + @"\g\common\" + "\uAC00\uAE00.txt")
            {
                var present = (ushort*)p; var missing = (ushort*)m; var folderGone = (ushort*)g; var elsewhere = (ushort*)o; var korean = (ushort*)k;
                Assert.False(cache.KnownMissing(present, out _));
                Assert.True(cache.KnownMissing(missing, out var error)); // the folder is listed on the way
                Assert.Equal(2u, error);
                Assert.True(cache.KnownMissing(folderGone, out error));
                Assert.Equal(3u, error);
                Assert.False(cache.KnownMissing(elsewhere, out _));
                Assert.False(cache.KnownMissing(korean, out _)); // outside ASCII: the disk is asked
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void AChangedFileIsFoundOnceItsFolderIsForgotten()
    {
        var root = Tree();
        try
        {
            var cache = Under(root + @"\g\");
            var created = Path.Combine(root, "g", "common", "new.txt");
            fixed (char* p = root + @"\g\common\new.txt")
            {
                var path = (ushort*)p;
                Assert.True(cache.KnownMissing(path, out _)); // listed once, without the file
                File.WriteAllText(created, "new");
                Assert.True(cache.KnownMissing(path, out _)); // the listing is from before the file
                cache.Forget(path);
                Assert.False(cache.KnownMissing(path, out _));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void AfterTheFirstTickNothingIsKept()
    {
        var root = Tree();
        try
        {
            var cache = Under(root + @"\g\");
            Span<byte> information = stackalloc byte[36];
            fixed (byte* at = information)
            {
                Assert.True(cache.TryAttributes(Utf8(root + @"\g\common\x.txt"), at, out _));
                cache.Reclaim();
                Assert.True(cache.Done);
                Assert.False(cache.TryAttributes(Utf8(root + @"\g\common\x.txt"), at, out _));
            }
            fixed (char* p = root + @"\g\common\no.txt") Assert.False(cache.KnownMissing((ushort*)p, out _));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void AFolderListingIsAskedInItsNewerForm()
    {
        var root = Tree();
        try
        {
            fixed (char* a = root + @"\g\common\*", b = root + @"\g\nodir\*")
            {
                var pattern = (ushort*)a; var missing = (ushort*)b;
                byte* data = stackalloc byte[592];
                var handle = VfsCache.ListFolder(pattern, data);
                try
                {
                    Assert.NotEqual(-1, handle);
                    Assert.Contains(new string((char*)(data + 44)), new[] { "sub", "x.txt", "UPPER.TXT", ".", ".." });
                }
                finally { if (handle != -1) FindClose(handle); }
                Assert.Equal(-1, VfsCache.ListFolder(missing, data)); // a folder that is not there
                Assert.Equal(3u, (uint)Marshal.GetLastPInvokeError());
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // ---- what the read hint makes of a call ----

    [Fact]
    public void APlainReadOfAnExistingFileGetsTheHintUnlessToldOtherwise()
    {
        const uint genericRead = 0x80000000, openExisting = 3;
        Assert.Equal((true, false), SeqReadHint.Kind(genericRead, openExisting, 0x80, 0));
        Assert.Equal((true, false), SeqReadHint.Kind(genericRead, openExisting, 0x08000080, 0)); // the hint again: nothing changes
        Assert.Equal((false, false), SeqReadHint.Kind(genericRead, openExisting, 0x02000000, 0)); // a folder
        Assert.Equal((false, false), SeqReadHint.Kind(genericRead, openExisting, 0x00200000, 0)); // a link itself
        Assert.Equal((false, false), SeqReadHint.Kind(genericRead, openExisting, 0x04000000, 0)); // one to delete on closing
        Assert.Equal((false, false), SeqReadHint.Kind(genericRead, openExisting, 0x80, 1)); // from a template
        Assert.Equal((false, false), SeqReadHint.Kind(0, openExisting, 0x80, 0)); // attributes only
        Assert.Equal((false, true), SeqReadHint.Kind(genericRead | 0x40000000, openExisting, 0x80, 0)); // writing too
        Assert.Equal((false, true), SeqReadHint.Kind(genericRead, 1, 0x80, 0)); // created anew
        Assert.Equal((false, false), SeqReadHint.Kind(genericRead | 0x80, openExisting, 0x80, 0)); // reading, and its attributes: not a plain read

        Assert.Equal(0x08000080u, SeqReadHint.WithHint(0x80));
        Assert.Equal(0x10000080u, SeqReadHint.WithHint(0x10000080)); // random access, overlapped or unbuffered: Windows is told how it is read
        Assert.Equal(0x40000080u, SeqReadHint.WithHint(0x40000080));
        Assert.Equal(0x20000080u, SeqReadHint.WithHint(0x20000080));
    }

    // ---- the installed game ----

    [Fact]
    public void TheGameImportsTheThreeFileFunctionsOnceEach()
    {
        var mapped = LoadLibraryExW(Path.Combine(InstalledGame.Dir, "hoi4.exe"), 0, 0x22); // as a data file: nothing of it runs
        Assert.NotEqual(0, mapped);
        try
        {
            var image = mapped & ~3;
            Assert.Equal(0x27907A0, (int)(SaveSpool.ImportSlots(image, "kernel32.dll", "GetFileAttributesExW").Single() - image));
            Assert.Equal(0x2790450, (int)(SaveSpool.ImportSlots(image, "kernel32.dll", "CreateFileW").Single() - image));
            Assert.Equal(0x2790780, (int)(SaveSpool.ImportSlots(image, "kernel32.dll", "FindFirstFileW").Single() - image));
        }
        finally { FreeLibrary(mapped); }
    }

    [Fact]
    public void OnlyWindowsOwnCodePassesAsTheOwnerOfAnImport()
    {
        Assert.True(NativeLibrary.TryLoad("kernel32.dll", out var kernel));
        Assert.True(VfsCache.SystemModule(NativeLibrary.GetExport(kernel, "SetLastError")));
        Assert.False(VfsCache.SystemModule(0));
        Assert.False(VfsCache.SystemModule(Kernel.Executable([0xC3]))); // nobody's memory
        Assert.True(NativeLibrary.TryLoad("ucrtbase.dll", out var crt)); // a library, but not Windows' own file calls
        Assert.False(VfsCache.SystemModule(NativeLibrary.GetExport(crt, "malloc")));
    }
}
