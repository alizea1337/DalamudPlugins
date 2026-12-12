using System;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public class MateriaExtractionTests
{
    private static readonly DateTime Start = new(2026, 12, 6, 18, 0, 0, DateTimeKind.Utc);

    private static DateTime At(double seconds) => Start.AddSeconds(seconds);

    [Fact]
    public void AnExtractionNobodyFinishesStopsCountingAsUnderWayAtItsTimeLimit()
    {
        // A run stopped mid-extraction and nothing ticks it any more: the slot stop mustn't stay off for ever.
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 2);
        Assert.True(e.UnderWay(At(59)));
        Assert.False(e.UnderWay(At(61)));
        Assert.True(e.TimedOut(At(61)));
    }

    [Fact]
    public void AnExpiredAttemptStillNeedsItsFinalTickBeforeTheCrafterCanMoveOn()
    {
        var e = new MateriaExtraction();
        Assert.False(e.Pending);
        e.Start(At(0), pieces: 2);
        Assert.True(e.TimedOut(At(61)));
        Assert.False(e.UnderWay(At(61))); // The slot stop is no longer blocked.
        Assert.True(e.Pending); // Still dispatch the timeout instead of starting again.
        e.BeginClosing(At(61));
        Assert.False(e.Closing(At(65)));
        Assert.True(e.Pending);
        e.End();
        Assert.False(e.Pending);
    }

    [Fact]
    public void TheTimeLimitGrowsWithThePiecesButIsNeverUnderAMinute()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), MateriaExtraction.TimeLimit(1));
        Assert.Equal(TimeSpan.FromSeconds(60), MateriaExtraction.TimeLimit(5));
        Assert.Equal(TimeSpan.FromSeconds(124), MateriaExtraction.TimeLimit(13));
    }

    [Fact]
    public void ACancelledExtractionIsNotUnderWay()
    {
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 3);
        e.End();
        Assert.False(e.UnderWay(At(1)));
        Assert.False(e.TimedOut(At(500)));
    }

    [Fact]
    public void NothingIsUnderWayBeforeAnExtractionStarts()
    {
        Assert.False(new MateriaExtraction().UnderWay(At(0)));
    }

    [Fact]
    public void PiecesCountWhenTheirSpiritbondResetsNotOnTheClick()
    {
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 3);
        e.Confirmed(At(1), pieces: 3);
        e.Confirmed(At(3), pieces: 3); // a second click the game didn't act on
        Assert.Equal(0, e.Extracted);
        e.Observe(pieces: 2);
        Assert.Equal(1, e.Extracted);
        e.Observe(pieces: 2);
        Assert.Equal(1, e.Extracted);
        e.Observe(pieces: 0);
        Assert.Equal(3, e.Extracted);
    }

    [Fact]
    public void AfterAClickItWaitsForThatPiecesMateriaBeforeLookingAtTheBagsAgain()
    {
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 3);
        Assert.False(e.AwaitingResult(At(0.5), pieces: 3)); // nothing clicked yet
        e.Confirmed(At(1), pieces: 3);
        Assert.True(e.AwaitingResult(At(2), pieces: 3));
        Assert.False(e.AwaitingResult(At(2.5), pieces: 2)); // its spiritbond reset: the materia is in
    }

    [Fact]
    public void A_due_gathering_window_only_waits_for_the_confirmed_piece()
    {
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 10);
        Assert.Equal(MateriaHandoff.Close, e.Handoff(At(0.5), pieces: 10, requested: true));
        Assert.Equal(MateriaHandoff.Continue, e.Handoff(At(0.5), pieces: 10, requested: false));
        e.Confirmed(At(1), pieces: 10);
        Assert.Equal(MateriaHandoff.Wait, e.Handoff(At(2), pieces: 10, requested: true));
        Assert.Equal(MateriaHandoff.Close, e.Handoff(At(3), pieces: 9, requested: true));
        e.BeginClosing(At(3));
        Assert.Equal(1, e.Extracted);
        Assert.False(e.UnderWay(At(4)));
        Assert.True(e.Closing(At(4)));
    }

    [Fact]
    public void A_handoff_survives_window_cleanup_but_never_carries_over_to_a_new_attempt()
    {
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 2);
        Assert.Equal(MateriaHandoff.Close, e.Handoff(At(1), pieces: 2, requested: true));
        e.BeginClosing(At(1));
        e.End();
        Assert.True(e.HandedOff);
        e.Start(At(3), pieces: 2);
        Assert.False(e.HandedOff);
        e.Confirmed(At(4), pieces: 2);
        Assert.Equal(MateriaHandoff.Wait, e.Handoff(At(5), pieces: 2, requested: true));
        Assert.False(e.HandedOff);
        Assert.Equal(MateriaHandoff.Close, e.Handoff(At(6), pieces: 1, requested: true));
        Assert.True(e.HandedOff);
    }

    [Fact]
    public void A_different_gearset_cannot_confirm_materia_that_never_arrived()
    {
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 4);
        e.Confirmed(At(1), pieces: 4);
        Assert.Equal(MateriaHandoff.Wait, e.Handoff(At(2), pieces: null, requested: false));
        Assert.Equal(MateriaHandoff.Close, e.Handoff(At(7), pieces: null, requested: false));
        Assert.Equal(0, e.Extracted);
    }

    [Fact]
    public void TheWaitForAPiecesMateriaIsBounded()
    {
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 3);
        e.Confirmed(At(1), pieces: 3);
        Assert.True(e.AwaitingResult(At(5.9), pieces: 3));
        Assert.False(e.AwaitingResult(At(6.1), pieces: 3));
    }

    [Fact]
    public void ClosingItsWindowsIsTriedAgainForAFewSecondsThenGivenUp()
    {
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 1);
        e.BeginClosing(At(10));
        Assert.False(e.UnderWay(At(10)));
        Assert.True(e.Closing(At(12)));
        Assert.False(e.Closing(At(13.5)));
    }

    [Fact]
    public void CancellingAnExtractionAlsoEndsItsClosingWindow()
    {
        var e = new MateriaExtraction();
        e.Start(At(0), pieces: 1);
        e.BeginClosing(At(10));
        Assert.True(e.Closing(At(11)));
        e.End();
        Assert.False(e.Closing(At(11)));
    }
}
