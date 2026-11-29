using Provenance.Core.Logic.Tour;
using Xunit;

namespace Provenance.Tests;

public class TourProgressTests
{
    [Fact]
    public void ANewTourShowsAndStartsAtTheWelcome()
    {
        var t = TourProgress.Fresh();
        Assert.True(t.Showing);
        Assert.Equal(TourStep.Welcome, t.Step);
        Assert.Equal(1, t.Number);
    }

    [Fact]
    public void TheStepsComeInTheAgreedOrder()
    {
        var t = TourProgress.Fresh();
        var seen = new System.Collections.Generic.List<TourStep> { t.Step };
        for (var i = 0; i < 10; i++)
        {
            t.Next();
            if (seen[^1] == t.Step) break;
            seen.Add(t.Step);
        }
        Assert.Equal(new[]
        {
            TourStep.Welcome, TourStep.Plugins, TourStep.Character, TourStep.Places,
            TourStep.Supplies, TourStep.Safety, TourStep.Interface, TourStep.Done,
        }, seen);
        Assert.Equal(8, t.Number);
        Assert.Equal(8, TourProgress.Count);
    }

    [Fact]
    public void BackGoesOneStepAndStopsAtTheWelcome()
    {
        var t = TourProgress.Fresh();
        t.Next();
        t.Next();
        t.Back();
        Assert.Equal(TourStep.Plugins, t.Step);
        t.Back();
        t.Back();
        Assert.Equal(TourStep.Welcome, t.Step);
    }

    [Fact]
    public void TheBarIsEmptyAtTheWelcomeAndFullAtTheEnd()
    {
        var t = TourProgress.Fresh();
        Assert.Equal(0f, t.Fraction);
        t.Next();
        Assert.Equal(1f / 7, t.Fraction, 3);
        while (t.Step != TourStep.Done) t.Next();
        Assert.Equal(1f, t.Fraction);
    }

    [Fact]
    public void ClosingTheWindowKeepsTheStepItWasOn()
    {
        // Nothing but finishing or skipping ends the tour: it is still showing, at the step left.
        var t = TourProgress.Fresh();
        t.Next();
        t.Next();
        Assert.True(t.Showing);
        Assert.Equal(TourStep.Character, t.Step);
    }

    [Fact]
    public void AStepFromANewerVersionResumesAtTheWelcome()
    {
        var t = new TourProgress { State = TourState.Showing, Step = (TourStep)42 };
        Assert.Equal(TourStep.Welcome, t.Step);
    }

    [Fact]
    public void FinishingEndsItWithoutASkipNote()
    {
        var t = TourProgress.Fresh();
        t.Finish();
        Assert.False(t.Showing);
        Assert.False(t.ShowsSkipNote);
    }

    [Fact]
    public void SkippingEndsItAndLeavesANoteUntilItIsClosed()
    {
        var t = TourProgress.Fresh();
        t.Next();
        t.Skip();
        Assert.False(t.Showing);
        Assert.True(t.ShowsSkipNote);
        t.CloseSkipNote();
        Assert.False(t.ShowsSkipNote);
    }

    [Fact]
    public void TakingItAgainStartsOverAtTheWelcomeAndDropsTheOldNote()
    {
        var t = TourProgress.Fresh();
        t.Next();
        t.Skip();
        t.Restart();
        Assert.True(t.Showing);
        Assert.Equal(TourStep.Welcome, t.Step);
        Assert.False(t.ShowsSkipNote);
    }

    [Fact]
    public void AnEndedTourCountsAsOverForAnExistingUser()
    {
        var t = TourProgress.Over();
        Assert.False(t.Showing);
        Assert.False(t.ShowsSkipNote);
    }

    [Fact]
    public void TheSafetyNoteIsForTheFirstTourOnly()
    {
        var t = TourProgress.Fresh();
        t.SafetyDefaultsSet = true;
        t.Next();
        Assert.True(t.SafetyDefaultsSet);
        t.Finish();
        Assert.False(t.SafetyDefaultsSet);
        t.SafetyDefaultsSet = true;
        t.Skip();
        Assert.False(t.SafetyDefaultsSet);
    }
}
