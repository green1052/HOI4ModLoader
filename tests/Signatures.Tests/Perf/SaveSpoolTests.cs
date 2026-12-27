using System.Runtime.InteropServices;
using System.Text;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The save spool on paper: which paths are saves, where a held save goes, how long paths are made, and the queue
/// that writes a save to a temporary file and then over the save.
/// </summary>
public unsafe class SaveSpoolTests
{
    private static byte* Utf8(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\0");
        var at = (byte*)NativeMemory.Alloc((nuint)bytes.Length);
        fixed (byte* source = bytes) Buffer.MemoryCopy(source, at, (nuint)bytes.Length, (nuint)bytes.Length);
        return at;
    }

    private static bool MentionsWide(string path)
    {
        fixed (char* at = path) return SaveSpool.MentionsSaves((ushort*)at);
    }

    private static void Free(byte* at) => NativeMemory.Free(at);

    // ---- what counts as a save ----

    [Theory]
    [InlineData("save games/autosave.hoi4", true)]
    [InlineData("/save games/autosave.hoi4", true)]
    [InlineData("Save Games\\Ironman_GER_1936_01_01.hoi4", true)]
    [InlineData("save games/autosave.tmp", true)]
    [InlineData("save games/a..hoi4", true)]        // two dots inside a name are a name
    [InlineData("save games/ab.hoi4", true)]
    [InlineData("save games/.hoi4", false)]         // no name of its own
    [InlineData("save games/autosave.txt", false)]
    [InlineData("save games/../autosave.hoi4", false)]
    [InlineData("save games/a:b.hoi4", false)]
    [InlineData("save games/a?.hoi4", false)]
    [InlineData("saves/autosave.hoi4", false)]
    [InlineData("", false)]
    public void ASaveIsAFileOfTheSaveGamesFolderEndingInHoi4OrTmp(string name, bool expected)
    {
        var at = Utf8(name);
        try { Assert.Equal(expected, SaveSpool.IsSavePath(at)); }
        finally { Free(at); }
    }

    [Fact]
    public void ASaveNameMayNotBeLongerThan512Characters()
    {
        var at = Utf8("save games/" + new string('a', 500) + ".hoi4");
        try { Assert.False(SaveSpool.IsSavePath(at)); }
        finally { Free(at); }
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("/", true)]
    [InlineData("\\", true)]
    [InlineData("SAVE GAMES/autosave.hoi4", true)]
    [InlineData("Save Games", true)]
    [InlineData("maps/provinces.bmp", false)]
    [InlineData("saves games/x", false)]
    public void TheSaveGamesFolderIsRecognisedWhateverItsCase(string path, bool expected)
    {
        var at = Utf8(path);
        try { Assert.Equal(expected, SaveSpool.MentionsSaves(at)); }
        finally { Free(at); }
    }

    [Theory]
    [InlineData("C:\\Users\\x\\Documents\\Paradox Interactive\\HOI4\\SAVE GAMES\\a.hoi4", true)]
    [InlineData("C:\\Windows\\notepad.exe", false)]
    public void TheSaveGamesFolderIsRecognisedInWindowsPathsToo(string path, bool expected) => Assert.Equal(expected, MentionsWide(path));

    // ---- where a held save goes ----

    [Fact]
    public void ASaveGoesToTheWriteFolderUnderItsOwnNameWithBackslashes()
    {
        Assert.True(SaveSpool.SavePath("C:/Users/x/Documents/Paradox Interactive/HOI4", "save games/a.hoi4", out var path));
        Assert.Equal(@"C:\Users\x\Documents\Paradox Interactive\HOI4\save games\a.hoi4", path);
        Assert.True(SaveSpool.SavePath(@"\root\x\", "/save games/sub/a.hoi4", out path));
        Assert.Equal(@"\root\x\save games\sub\a.hoi4", path);
    }

    [Theory]
    [InlineData("a:b.hoi4")]
    [InlineData("a/../b.hoi4")]
    [InlineData("/../b.hoi4")]
    [InlineData("a/*.hoi4")]
    public void ASaveNameWithADriveAWildcardOrAParentFolderIsRefused(string name) =>
        Assert.False(SaveSpool.SavePath("C:/root", name, out _));

    [Fact]
    public void AnEmptyFolderOrNameIsRefused()
    {
        Assert.False(SaveSpool.SavePath("", "save games/a.hoi4", out _));
        Assert.False(SaveSpool.SavePath("C:/root", "", out _));
        Assert.False(SaveSpool.SavePath("\\", "save games/a.hoi4", out _));
    }

    // ---- long paths ----

    [Fact]
    public void AShortAbsolutePathIsTakenAsItIsWithBackslashes()
    {
        Assert.Equal(@"C:\a\b.hoi4", SaveSpool.Full(@"C:/a/b.hoi4"));
        Assert.Equal(@"\\server\share\b.hoi4", SaveSpool.Full(@"\\server\share\b.hoi4"));
        Assert.Equal(@"\\?\C:\a\b.hoi4", SaveSpool.Full(@"\\?\C:\a\b.hoi4"));
    }

    [Fact]
    public void ALongOrRelativePathIsMadeFullAndExtended()
    {
        var longPath = @"C:\" + new string('a', 200) + @"\b.hoi4";
        var full = SaveSpool.Full(longPath);
        Assert.StartsWith(@"\\?\C:\", full);
        Assert.EndsWith("b.hoi4", full);
        Assert.StartsWith(@"\\?\", SaveSpool.Full("relative\\path.hoi4"));
        Assert.StartsWith(@"\\?\UNC\server\", SaveSpool.Full(@"\\server\share\" + new string('a', 200) + @"\b.hoi4"));
    }

    // ---- the disk ----

    private static string Folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "hoi4 perf save spool " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void TheQueueWritesASaveWholeAndNothingTemporaryIsLeft()
    {
        var folder = Folder();
        var target = Path.Combine(folder, "autosave.hoi4");
        var queue = new SaveSpool.CommitQueue(8);
        var bytes = Encoding.UTF8.GetBytes("HOI4txt\nfirst\n");
        try
        {
            Assert.True(queue.Submit(target, bytes));
            Assert.True(queue.Wait(10_000));
            Assert.False(queue.Pending);
            Assert.Equal(bytes, File.ReadAllBytes(target));

            Assert.True(queue.Submit(target, Encoding.UTF8.GetBytes("HOI4txt\nsecond, longer\n")));
            Assert.True(queue.Wait(10_000));
            Assert.Equal("HOI4txt\nsecond, longer\n", File.ReadAllText(target));
        }
        finally { queue.Dispose(); }
        Assert.Equal([target], Directory.GetFiles(folder));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void AHurriedWriteReplacesTheSaveToo()
    {
        var folder = Folder();
        var target = Path.Combine(folder, "autosave.hoi4");
        File.WriteAllText(target, "old");
        Assert.True(SaveSpool.Put(target, Encoding.UTF8.GetBytes("new"), sync: true));
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal([target], Directory.GetFiles(folder));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void AWriteToAFolderThatIsNotThereFails()
    {
        var missing = Path.Combine(Path.GetTempPath(), "hoi4 perf save spool missing " + Guid.NewGuid().ToString("N"), "a.hoi4");
        Assert.False(SaveSpool.Put(missing, Encoding.UTF8.GetBytes("x"), sync: true));
        Assert.False(SaveSpool.Put(missing, Encoding.UTF8.GetBytes("x"), sync: false));
    }

    [Fact]
    public void TheImportSlotsOfARuntimeLibraryNameTheFunctionsAddress()
    {
        Assert.True(NativeLibrary.TryLoad("ucrtbase.dll", out var crt));
        Assert.True(NativeLibrary.TryLoad("kernel32.dll", out var kernel));
        var exit = NativeLibrary.GetExport(kernel, "ExitProcess");
        var slots = SaveSpool.ImportSlots(crt, "api-ms-win-core-processthreads-l1-1-0.dll", "ExitProcess");
        Assert.NotEmpty(slots);
        Assert.All(slots, slot => Assert.Equal(exit, *(nint*)slot));
        Assert.Empty(SaveSpool.ImportSlots(crt, "kernel32.dll", "ExitProcess"));
    }
}
