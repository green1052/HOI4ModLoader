using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The transfer window on paper: how wide it is from the acknowledgements and the network's refusals, how many
/// chunks may go out at once with and without the pacing, and when a stalled transfer is sent again.
/// </summary>
public class TransferWindowTests
{
    private static readonly TransferWindow.Settings Defaults = new(true, 48, 32, true, true, 10);
    private const nint Transfer = 0x1234;

    private static TransferWindow.Controller Control(TransferWindow.Settings settings)
    {
        var control = new TransferWindow.Controller();
        control.Configure(settings);
        return control;
    }

    // ---- the settings' bounds ----

    [Fact]
    public void TheSettingsAreHeldToTheirBounds()
    {
        var control = Control(new TransferWindow.Settings(true, 1000, 3, true, true, 0));
        Assert.Equal(128u, control.Most);
        Assert.Equal(8u, control.Initial); // 3 counts from 8
        Assert.Equal(2, control.Timeout);
        control = Control(new TransferWindow.Settings(true, 20, 60, true, true, 30));
        Assert.Equal((20u, 20u), (control.Most, control.Initial)); // the initial one is never above the most
        Assert.Equal(30, control.Timeout);
    }

    // ---- the window from the acknowledgements ----

    [Fact]
    public void ATransferStartsAtTheInitialWindowAndGrowsByOneEveryFourAcknowledgementsUpToTheMost()
    {
        var control = Control(Defaults);
        Assert.Equal(32u, control.Started(Transfer, 1000, 1));
        Assert.Equal(1, control.Active);
        var completed = true;
        for (var acked = 1; acked <= 4 * 16 + 1; acked++) control.Acknowledged(Transfer, acked, 1000, 1 + acked * 0.01, out completed, -1);
        Assert.False(completed);
        Assert.Equal(48u, control.Target(Transfer, 1000, 3)); // 32 + 16, and no further
        for (var acked = 65; acked <= 200; acked++) control.Acknowledged(Transfer, acked, 1000, 3 + acked * 0.01, out completed, -1);
        Assert.Equal(48u, control.Target(Transfer, 1000, 6));
    }

    [Fact]
    public void ATransferWithEveryChunkAcknowledgedIsCompleteAndLosesItsSlot()
    {
        var control = Control(Defaults);
        control.Started(Transfer, 10, 1);
        var window = control.Acknowledged(Transfer, 10, 10, 2, out var completed, 9);
        Assert.True(completed);
        Assert.Equal(32u, window);
        Assert.Equal(0, control.Active);
    }

    [Fact]
    public void TwoRefusedPacketsInARowHalveTheWindowButNeverBelowTheGamesOwnEight()
    {
        var control = Control(Defaults);
        control.Started(Transfer, 1000, 1);
        for (var acked = 1; acked <= 64; acked++) control.Acknowledged(Transfer, acked, 1000, acked * 0.01, out _, -1);
        Assert.Equal(48u, control.Pressured(Transfer, 1));    // one alone halves nothing
        control.Acknowledged(Transfer, 65, 1000, 1.1, out _, -1);
        Assert.Equal(48u, control.Pressured(Transfer, 1.2));  // the acknowledgement made the earlier one not count
        Assert.Equal(24u, control.Pressured(Transfer, 1.3));
        Assert.Equal(24u, control.Pressured(Transfer, 1.4));  // the first of the next pair
        Assert.Equal(12u, control.Pressured(Transfer, 1.5));
        Assert.Equal(12u, control.Pressured(Transfer, 1.6));
        Assert.Equal(8u, control.Pressured(Transfer, 1.7));   // 6 would be below the game's own
        Assert.Equal(8u, control.Target(Transfer, 1000, 1.8));
    }

    [Fact]
    public void ATransferThatStartsAgainBeginsAtTheInitialWindow()
    {
        var control = Control(Defaults);
        control.Started(Transfer, 1000, 1);
        for (var acked = 1; acked <= 64; acked++) control.Acknowledged(Transfer, acked, 1000, acked * 0.01, out _, -1);
        Assert.Equal(48u, control.Target(Transfer, 1000, 1));
        control.Destroyed(Transfer);
        Assert.Equal(0, control.Active);
        Assert.Equal(32u, control.Started(Transfer, 1000, 2));
        Assert.Equal(32u, control.Target(0x5678, 1000, 3)); // a transfer asked about gets a slot
        Assert.Equal(2, control.Active);
    }

    [Fact]
    public void TheRoundTripTimeIsMeasuredFromTheSendOfTheAcknowledgedChunk()
    {
        var control = Control(Defaults);
        control.Started(Transfer, 1000, 1);
        Assert.Equal(0.05, control.MinRtt(Transfer));
        control.Dispatched(Transfer, 3, 1.5);
        control.Acknowledged(Transfer, 1, 1000, 1.52, out _, 3);
        Assert.Equal(0.02, control.MinRtt(Transfer), 9);
        Assert.Equal(0.05, control.MinRtt(0x5678)); // a transfer without a slot
    }

    // ---- how many chunks go out now ----

    [Fact]
    public void WithoutThePacingEveryChunkAskedForGoesOut()
    {
        var control = Control(Defaults with { Pacing = false });
        control.Started(Transfer, 1000, 1);
        Assert.Equal(20u, control.Budget(Transfer, 0, 20, 1));
        Assert.Equal(0u, control.Budget(Transfer, 0, 0, 1));
    }

    [Fact]
    public void WithThePacingTheFirstBurstComesFromABucketOfTwelveAndNeverLessThanTheGamesOwnEight()
    {
        var control = Control(Defaults);
        control.Started(Transfer, 1000, 1);
        Assert.Equal(10u, control.Budget(Transfer, 0, 10, 1)); // the bucket holds half the window, at most 12
        Assert.Equal(8u, control.Budget(Transfer, 0, 10, 1));  // 2 left: the game's own 8 at the least
        Assert.Equal(8u, control.Budget(Transfer, 0, 10, 1));
        Assert.Equal(3u, control.Budget(Transfer, 5, 10, 1));  // 5 are out, the bucket is empty: 3 make the 8
        Assert.Equal(10u, control.Budget(Transfer, 0, 10, 2)); // a second later the bucket is full again
    }

    // ---- a transfer that stalls ----

    [Fact]
    public void AStalledTransferHalvesItsWindowAndIsSentAgainAtMostEightTimes()
    {
        var control = Control(Defaults);
        control.Started(Transfer, 1000, 1);
        Assert.Equal(0u, control.Stall(Transfer, 0, 8, 3, 1000, 10.9)); // not yet ten seconds
        Assert.Equal(16u, control.Stall(Transfer, 0, 8, 3, 1000, 11));
        Assert.Equal(0u, control.Stall(Transfer, 0, 8, 3, 1000, 20.9)); // the time counts from the stall
        Assert.Equal(8u, control.Stall(Transfer, 0, 8, 3, 1000, 21));
        for (var round = 0; round < 6; round++) Assert.Equal(8u, control.Stall(Transfer, 0, 8, 3, 1000, 31 + round * 10));
        Assert.Equal(0u, control.Stall(Transfer, 0, 8, 3, 1000, 100)); // the ninth is not sent again
    }

    [Fact]
    public void NothingIsSentAgainWhileChunksAreWaitingOrNoneAreOut()
    {
        var control = Control(Defaults);
        control.Started(Transfer, 1000, 1);
        Assert.Equal(0u, control.Stall(Transfer, 5, 4, 3, 1000, 100)); // the window has room: the loop sends them
        Assert.Equal(0u, control.Stall(Transfer, 0, 0, 3, 1000, 100));
        Assert.Equal(0u, control.Stall(Transfer, 0, 8, 1000, 1000, 100)); // complete
        Assert.Equal(0u, control.Stall(0, 0, 8, 3, 1000, 100));
    }

    // ---- only new acknowledgments count ----

    [Fact]
    public void OnlyANewAcknowledgmentIsProgressAndStartsTheStallRoundsOver()
    {
        var control = Control(Defaults);
        control.Started(Transfer, 200, 1);
        control.Acknowledged(Transfer, 4, 200, 1, out _, -1);
        control.Pressured(Transfer, 1.5);
        Assert.Equal(16u, control.Pressured(Transfer, 1.6));
        for (var round = 0; round < 8; round++) Assert.Equal(8u, control.Stall(Transfer, 0, 16, 4, 200, 11 + round * 10));
        Assert.Equal(0u, control.Stall(Transfer, 0, 16, 4, 200, 100));                      // every round is used up
        Assert.Equal(8u, control.Acknowledged(Transfer, 5, 200, 101, out var completed, -1)); // a new chunk acknowledged starts them over
        Assert.False(completed);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(8u, control.Acknowledged(Transfer, 5, 200, 102 + i, out completed, -1)); // the same total again: no fourth of a streak, no progress
            Assert.False(completed);
        }
        Assert.Equal(0u, control.Stall(Transfer, 0, 9, 5, 200, 110.9));                      // still 9.9 s since the real one
        for (var round = 0; round < 8; round++) Assert.Equal(8u, control.Stall(Transfer, 0, 9, 5, 200, 111 + round * 10));
        Assert.Equal(8u, control.Acknowledged(Transfer, 5, 200, 200, out completed, -1));   // the same total again leaves the rounds used up
        Assert.False(completed);
        Assert.Equal(0u, control.Stall(Transfer, 0, 9, 5, 200, 300));
        control.Acknowledged(Transfer, 200, 200, 301, out completed, -1);
        Assert.True(completed);
        Assert.Equal(0, control.Active);
    }
}
