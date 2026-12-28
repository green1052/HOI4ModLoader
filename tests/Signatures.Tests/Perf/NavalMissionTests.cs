using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A naval mission's hourly update in the installed game: where its spotting block is, and the three flags whose being
/// on makes the game's own code run; and where a task force's second modifier is summed.
/// </summary>
public unsafe class NavalMissionTests
{
    [Fact]
    public void TheSpottingsPlacesAndFlagsAreWhereTheInstalledGameHasThem()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var start = image.FindAll(Performance.Signatures.NavalSpotting)[0];
        var places = NavalSpotting.Read(image, start, image.Function(start));
        Assert.InRange(places.Mid - start, 1, places.End - start - 1);
        Assert.InRange(places.End - start, 17, 0x200);
        Assert.True(image.InCode(places.Mid, 5));
        Assert.True(image.InCode(places.End, 4));
        Assert.True(image.InData(places.Log, 1));
        Assert.True(image.InData(places.Desync, 1));
        Assert.True(image.InData(places.Assert, 1));
        Assert.NotEqual(places.Log, places.Desync);
    }

    [Fact]
    public void TheSumOfTheTaskForcesSecondModifierIsWhereTheInstalledGameHasIt()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var site = image.FindAll(Performance.Signatures.TaskForceModifier)[0];
        var end = image.Function(site).End;
        Assert.Equal((byte)0xE8, *(byte*)(site - 5)); // right after a call
        var skip = TaskForceWeather.Read(site, end);
        Assert.Equal(site + 0x35, skip); // after add [rsi],rdx
        Assert.True(image.InCode(skip, 1));
    }
}
