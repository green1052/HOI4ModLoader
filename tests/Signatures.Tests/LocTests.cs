using HOI4ModLoader;

namespace Signatures.Tests;

public class LocTests
{
    /// <summary>The game's language comes from settings.txt, or from pdx_settings.txt where the game has not (re)written that yet.</summary>
    [Fact]
    public void ReadsTheLanguageFromEitherSettingsFile()
    {
        const string pdx = "\"Graphics\"={\n}\n\"System\"={\n\t\"language\"={\n\t\tvalue=\"l_korean\"\n\t\tversion=0\n\t}\n}";
        Assert.Equal("korean", Loc.LanguageOf("gui_scale=1.000\nlanguage=\"l_korean\"\n", pdx));
        Assert.Equal("korean", Loc.LanguageOf("", pdx));
        Assert.Equal("", Loc.LanguageOf("", ""));
        Assert.Equal("", Loc.LanguageOf("", pdx.Replace("l_korean", "l_")));
    }
}
