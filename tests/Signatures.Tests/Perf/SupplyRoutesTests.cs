using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The non-local routes' scope on paper: the memo makes room for the game's provinces only when they fit between its least and its most.</summary>
public class SupplyRoutesTests
{
    [Fact]
    public void TheMemoMakesRoomForTheGamesProvincesOnlyWhenTheyFit()
    {
        Assert.Equal(32768u, SupplyMemo.RoutesCapacity(0));      // no game state
        Assert.Equal(32768u, SupplyMemo.RoutesCapacity(32768));  // the least is not more than the least
        Assert.Equal(32769u, SupplyMemo.RoutesCapacity(32769));
        Assert.Equal(65536u, SupplyMemo.RoutesCapacity(65536));  // the most
        Assert.Equal(32768u, SupplyMemo.RoutesCapacity(65537));  // beyond the most: the least
        Assert.Equal(32768u, SupplyMemo.RoutesCapacity(-1));
    }
}
