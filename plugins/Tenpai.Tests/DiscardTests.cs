using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public sealed class DiscardTests
{
    [Fact]
    public void ADiscardHighlightsTheTileByItsFaceThenCommitsItsSlotAsTheWindowDoes()
    {
        // The window's own discard, captured from manual play: [15, face] raises the tile (6 to 30), [7, slot] commits it;
        // the drawn tile is slot 13.
        Assert.Equal(new[] { new[] { 15, 76004 }, new[] { 7, 4 } }, DiscardInput.For(new Slot(4, 76004)));
        Assert.Equal(new[] { new[] { 15, 76001 }, new[] { 7, 0 } }, DiscardInput.For(new Slot(0, 76001)));
        Assert.Equal(new[] { new[] { 15, 76068 }, new[] { 7, 13 } }, DiscardInput.For(new Slot(13, 76068)));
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
    public void TheRaiseTheTurnStartsWithIsTheGamesOwnAndNeverStopsAutoplay()
    {
        // 2026-12-21: the drawn tile (13) read as raised from the turn's first reading, and autoplay handed every turn over.
        var watch = new RaiseWatch();
        var planned = new Slot(4, 76005);
        watch.Observe(prompt: 8, state: 30, selected: 13, now: 0);
        Assert.False(watch.Blocked(planned));
        watch.Observe(8, 30, 13, 5000);
        Assert.False(watch.Blocked(planned));
        // It settling down, or coming back, is no choice either.
        watch.Observe(8, 30, -1, 5100);
        watch.Observe(8, 30, 13, 5600);
        Assert.False(watch.Blocked(planned));
    }

    [Fact]
    public void ARaiseThatMovesToAnotherTileAndStaysIsThePlayerChoosing()
    {
        var watch = new RaiseWatch();
        var planned = new Slot(4, 76005);
        watch.Observe(8, 30, -1, 0);
        watch.Observe(8, 30, 6, 1000);
        // A raise that only flickers (an animation, a cursor passing over) is not held long enough; until it is, autoplay waits.
        Assert.False(watch.Blocked(planned));
        Assert.True(watch.Unsettled);
        watch.Observe(8, 30, 6, 1200);
        Assert.False(watch.Blocked(planned));
        watch.Observe(8, 30, 6, 1300);
        Assert.True(watch.Blocked(planned));
        Assert.False(watch.Unsettled);
        Assert.Equal(6, watch.Choice);
        // The player raising the planned tile itself blocks nothing.
        Assert.False(watch.Blocked(new Slot(6, 76007)));
        // A new prompt starts from what it first shows.
        watch.Observe(12, 30, 6, 2000);
        Assert.False(watch.Blocked(planned));
    }

    [Fact]
    public void ARaiseOutsideTheGamesSelectingStateIsNoChoice()
    {
        // 6 is the turn before any tile is highlighted: a raise there (the drawn tile sliding in, a hover) is the game's.
        var watch = new RaiseWatch();
        var planned = new Slot(4, 76005);
        watch.Observe(8, 6, -1, 0);
        watch.Observe(8, 6, 13, 100);
        watch.Observe(8, 6, 13, 900);
        Assert.False(watch.Blocked(planned));
        // Highlighting moves the game to 30: from then on a held raise counts.
        watch.Observe(8, 30, 13, 1000);
        watch.Observe(8, 30, 13, 1300);
        Assert.True(watch.Blocked(planned));
    }

    [Fact]
    public void AMovedRaiseThatGoesBackBeforeItHoldsStartsOver()
    {
        var watch = new RaiseWatch();
        var planned = new Slot(4, 76005);
        watch.Observe(8, 30, -1, 0);
        watch.Observe(8, 30, 6, 100);
        watch.Observe(8, 30, -1, 300);
        watch.Observe(8, 30, 7, 350);
        watch.Observe(8, 30, 7, 600);
        Assert.False(watch.Blocked(planned));
        watch.Observe(8, 30, 7, 650);
        Assert.True(watch.Blocked(planned));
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
