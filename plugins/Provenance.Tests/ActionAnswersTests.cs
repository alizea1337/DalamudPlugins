using Provenance.Core.Logic.Diagnostics;
using Xunit;

namespace Provenance.Tests;

/// <summary>The debug lines that say how the game answered: one for each thing done, never one a frame.</summary>
public class ActionAnswersTests
{
    [Fact]
    public void TheFirstRefusalSoonAfterAClickIsItsAnswer()
    {
        var answers = new ActionAnswers();
        answers.Did("a click on a node", 10);
        Assert.Equal("the game refused a click on a node: message row 1310, 0.25 s after it", answers.Refused(1310, 10.25));
        Assert.Null(answers.Refused(1310, 10.5)); // said once
        answers.Did("a click on a node", 12);
        Assert.NotNull(answers.Refused(1316, 12));
    }

    [Fact]
    public void ARefusalInTheClicksOwnMomentIsItsAnswer()
    {
        // As the watcher works it out a frame later, from the clock's milliseconds: a hair before the click by the rounding.
        const long clicked = 86400100;
        var answers = new ActionAnswers();
        answers.Did("a click on a node", clicked / 1000d);
        Assert.Equal("the game refused a click on a node: message row 1310, 0.00 s after it", answers.Refused(1310, (clicked + 16) / 1000d - 16 / 1000d));
    }

    [Fact]
    public void ARefusalLongAfterOrBeforeOrWithNothingDoneIsNotOurs()
    {
        var answers = new ActionAnswers();
        Assert.Null(answers.Refused(579, 1));
        answers.Did("Mount", 10);
        Assert.Null(answers.Refused(579, 9.9));
        Assert.Null(answers.Refused(579, 12.5));
    }

    [Fact]
    public void MountIsMeasuredFromTheEndOfTheLoadingScreenToTheFrameTheGameWouldTakeIt()
    {
        var wait = new MountWait();
        Assert.Null(wait.Frame(1, applies: true, status: 0)); // nothing to measure from
        wait.Begin("the loading screen", 10);
        Assert.Null(wait.Frame(10, true, 579));
        Assert.Null(wait.Frame(11.4, true, 579));
        Assert.Equal("the game would take Mount 1.50 s after the loading screen (until then message row 579)", wait.Frame(11.5, true, 0));
        Assert.Null(wait.Frame(11.6, true, 0));
        Assert.False(wait.Waiting);
    }

    [Fact]
    public void AMountTakenAtOnceSaysSo()
    {
        var wait = new MountWait();
        wait.Begin("the node closed", 10);
        Assert.Equal("the game would take Mount 0.00 s after the node closed", wait.Frame(10, true, 0));
    }

    [Fact]
    public void AMountNeverTakenEndsTheMeasurement()
    {
        var wait = new MountWait();
        wait.Begin("the loading screen", 10);
        Assert.Null(wait.Frame(25, true, 654));
        Assert.Equal("the game wouldn't take Mount within 15 s after the loading screen (message row 654)", wait.Frame(25.1, true, 654));
        Assert.Null(wait.Frame(25.2, true, 654));
    }

    [Fact]
    public void SomethingNewHoldingTheCharacterEndsItWithoutALine()
    {
        var wait = new MountWait();
        wait.Begin("the node closed", 10);
        Assert.Null(wait.Frame(10.5, applies: false, status: 0));
        Assert.Null(wait.Frame(11, applies: true, status: 0));
    }

    [Fact]
    public void ANodesOpeningIsTimedFromTheClickThatOpenedIt()
    {
        var node = new NodeOpening();
        node.Clicked(1, 10);
        Assert.Null(node.Frame(10.5, window: false, acting: false));
        Assert.Null(node.Frame(11, window: true, acting: false));
        Assert.Null(node.Frame(11.4, window: true, acting: false));
        Assert.Equal("node opened: its window was ready 1.00 s after the click, the first action ran 0.50 s later", node.Frame(11.5, true, true));
        Assert.Null(node.Frame(11.6, true, true));

        node.Clicked(1, 20);
        node.Clicked(1, 21.5);
        node.Frame(22, true, false);
        Assert.StartsWith("node opened: its window was ready 0.50 s after the click (the 2nd)", node.Frame(23, true, true));
    }

    [Fact]
    public void ClicksOnANodeThatNeverOpenedAreNotCountedForTheNext()
    {
        var node = new NodeOpening();
        node.Clicked(1, 10);
        node.Clicked(1, 11);
        node.Clicked(2, 20);
        node.Frame(21, true, false);
        Assert.Equal("node opened: its window was ready 1.00 s after the click, the first action ran 1.00 s later", node.Frame(22, true, true));
    }

    [Fact]
    public void ANodeThatNeverOpensOrIsLeftAloneGivesNoLine()
    {
        var node = new NodeOpening();
        node.Clicked(1, 10);
        Assert.Null(node.Frame(71, false, false));
        Assert.False(node.Watching);
        node.Clicked(1, 80);
        node.Frame(81, true, false);
        Assert.Null(node.Frame(82, false, false)); // closed again
        Assert.Null(node.Frame(83, true, true)); // another node, not ours
    }
}
