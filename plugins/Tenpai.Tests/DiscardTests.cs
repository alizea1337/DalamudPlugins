using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public sealed class DiscardTests
{
    [Fact]
    public void AHandSlotIsDiscardedByItsSlotAndTheDrawnTileByTheGamesOwnTimeoutMove()
    {
        Assert.Equal(new[] { 7, 4 }, DiscardInput.For(new Slot(4, 76004)));
        Assert.Equal(new[] { 7, 0 }, DiscardInput.For(new Slot(0, 76001)));
        Assert.Equal(new[] { 8 }, DiscardInput.For(new Slot(13, 76068)));
    }

    [Fact]
    public void ATileThePlayerRaisedThemselvesStopsAutoplayUnlessItIsThePlannedOne()
    {
        var tile = new Slot(6, 76007);
        Assert.False(DiscardInput.Blocked(-1, tile));
        Assert.False(DiscardInput.Blocked(6, tile));
        Assert.True(DiscardInput.Blocked(5, tile));
        Assert.True(DiscardInput.Blocked(-2, tile));
    }

    [Fact]
    public void TheDiscardIsConfirmedByTheTileThatLandsInTheOwnRiver()
    {
        var check = new DiscardCheck();
        Assert.Equal(Landing.None, check.Observe([[3]], 0));
        check.Sent(kind: 9, riverSlots: 1, now: 100);
        Assert.Equal(Landing.Waiting, check.Observe([[3]], 300));
        Assert.Equal(Landing.Landed, check.Observe([[3], [9]], 600));
        Assert.Equal(Landing.None, check.Observe([[3], [9]], 700));
    }

    [Fact]
    public void ADifferentTileInTheRiverIsAWrongDiscardOnceTwoReadingsAgree()
    {
        var check = new DiscardCheck();
        check.Sent(kind: 9, riverSlots: 0, now: 0);
        Assert.True(check.Pending);
        Assert.Equal(Landing.Waiting, check.Observe([[10]], 400));
        Assert.Equal(Landing.Waiting, check.Observe([[10]], 500));
        Assert.Equal(Landing.Wrong, check.Observe([[10]], 600));
        Assert.Equal(10, check.LastSeen);
        Assert.False(check.Pending);
    }

    [Fact]
    public void AStaleFaceThatTurnsIntoThePlannedTileIsALanding()
    {
        var check = new DiscardCheck();
        check.Sent(kind: 9, riverSlots: 0, now: 0);
        Assert.Equal(Landing.Waiting, check.Observe([[10]], 400));
        Assert.Equal(Landing.Landed, check.Observe([[9]], 450));
    }

    [Fact]
    public void ARiverThatJumpsByMoreThanOneTileCannotBeJudged()
    {
        var check = new DiscardCheck();
        // One short reading at send time (a flickering node) must not make an old discard look wrong.
        check.Sent(kind: 9, riverSlots: 1, now: 0);
        Assert.Equal(Landing.Unseen, check.Observe([[3], [4], [9]], 400));
    }

    [Fact]
    public void AClaimedDiscardWithoutAFaceCannotBeCheckedAndANewHandEndsTheCheck()
    {
        var check = new DiscardCheck();
        check.Sent(kind: 9, riverSlots: 2, now: 0);
        Assert.Equal(Landing.Landed, check.Observe([[1], [2], []], 400));
        check.Sent(kind: 9, riverSlots: 2, now: 1000);
        // A new deal empties the river: nothing to compare.
        Assert.Equal(Landing.Unseen, check.Observe([], 1200));
    }

    [Fact]
    public void ADiscardThatNeverLandsIsReportedOnceAfterFiveSeconds()
    {
        var check = new DiscardCheck();
        check.Sent(kind: 9, riverSlots: 0, now: 0);
        Assert.Equal(Landing.Waiting, check.Observe([], 4999));
        Assert.Equal(Landing.Unseen, check.Observe([], 5000));
        Assert.Equal(Landing.None, check.Observe([], 5100));
    }
}

public sealed class AimTests
{
    [Fact]
    public void RiichiOutlinesItsLineWhileTheCallListShowsThenTheTile()
    {
        Assert.Equal(Aim.Option, Aiming.Of(Call.Riichi, options: 2));
        Assert.Equal(Aim.Tile, Aiming.Of(Call.Riichi, options: 0));
        Assert.Equal(Aim.Tile, Aiming.Of(Call.Discard, options: 0));
        Assert.Equal(Aim.Option, Aiming.Of(Call.Pon, options: 3));
        Assert.Equal(Aim.Option, Aiming.Of(Call.Pass, options: 2));
        Assert.Equal(Aim.None, Aiming.Of(Call.Next, options: 0));
    }
}
