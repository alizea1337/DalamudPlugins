using Gambit.Logic;
using Xunit;

namespace Gambit.Tests;

public sealed class PlacementTests
{
    private static readonly Card Planned = new(5, 3, 7, 2), Other = new(1, 9, 4, 6);

    private static PlacementCheck Sent(int played = 4)
    {
        var check = new PlacementCheck();
        check.Sent(4, Planned, played, 1000);
        return check;
    }

    [Fact]
    public void ThePlannedCardInThePlannedCellIsALanding()
    {
        var check = Sent();
        Assert.Equal(Placed.Waiting, check.Observe(default, 4, 1090));
        Assert.Equal(Placed.Landed, check.Observe(Planned, 5, 1180));
        Assert.False(check.Pending);
        Assert.Equal(Placed.None, check.Observe(Planned, 5, 1270));
    }

    [Fact]
    public void ACellStillEmptyAfterFiveSecondsIsAMissedPlacement()
    {
        var check = Sent();
        Assert.Equal(Placed.Waiting, check.Observe(default, 4, 5900));
        Assert.Equal(Placed.Missing, check.Observe(default, 4, 6000));
        Assert.False(check.Pending);
    }

    [Fact]
    public void AnotherCardSeenTwiceApartIsAWrongPlacementButAOneFrameFlickerIsNot()
    {
        var flicker = Sent();
        Assert.Equal(Placed.Waiting, flicker.Observe(Other, 5, 1090));
        Assert.Equal(Placed.Landed, flicker.Observe(Planned, 5, 1180));

        var wrong = Sent();
        Assert.Equal(Placed.Waiting, wrong.Observe(Other, 5, 1090));
        Assert.Equal(Placed.Wrong, wrong.Observe(Other, 5, 1270));
        Assert.Equal(Other, wrong.LastSeen);
    }

    [Fact]
    public void ABoardThatEmptiesForANewRoundLeavesThePlacementUnseen()
    {
        var check = Sent(8);
        Assert.Equal(Placed.Unseen, check.Observe(default, 0, 1500));
        Assert.False(check.Pending);
    }

    [Fact]
    public void NothingSentIsNothingToJudge() => Assert.Equal(Placed.None, new PlacementCheck().Observe(Other, 3, 1000));
}
