using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Links;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Taking one link, frame by frame: talk to its holder, the menu entry, Yes only to its own question, the aethernet's
/// list; then the wait for the character to stand at its far end. Every wait bounded, tried once more, then a reason.
/// </summary>
public class NavLinkTakeTests
{
    private const double Frame = 1 / 30.0;

    private static readonly NavLink Lift = new(131092, 128, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), new Vector3(8, 40, 17), new Vector3(-10, 91, -16),
        131092, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");

    /// <summary>The game as the take sees it, and what it was told to do.</summary>
    private sealed class Game
    {
        public double T;
        public Vector3 At = new(8, 40, 15);
        public bool Loading, Busy, Holder = true, Occupied;
        public LinkWindow Window;
        public bool Ours = true, MenuHasOurs = true;

        public LinkSense See() => new(T, At, Loading, Busy, Holder, Window, Ours, MenuHasOurs, Occupied);

        public LinkStep Step(LinkTake take)
        {
            var s = take.Tick(See());
            T += Frame;
            return s;
        }

        /// <summary>Frames until the take asks for this act (or ends); the step that did.</summary>
        public LinkStep Until(LinkTake take, LinkAct act, double seconds = 10)
        {
            var s = Step(take);
            for (var end = T + seconds; T < end && s.Act != act && !s.Done && s.Failure == null; ) s = Step(take);
            return s;
        }

        public void Run(LinkTake take, double seconds)
        {
            for (var end = T + seconds; T < end; ) Step(take);
        }
    }

    [Fact]
    public void TalkMenuYesThenTheRideEndsAtTheFarEnd()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);

        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Window = LinkWindow.Menu;
        Assert.Equal(LinkAct.Choose, g.Step(take).Act);
        g.Window = LinkWindow.YesNo;
        Assert.Equal(LinkAct.Yes, g.Step(take).Act);
        g.Window = LinkWindow.None;
        g.Occupied = true;
        g.Run(take, 2);
        // The fade: the character is put down at the far end.
        g.At = Lift.To + new Vector3(1, 0, 1);
        g.Occupied = false;
        var s = g.Step(take);
        Assert.True(s.Done);
        Assert.Null(s.Failure);
    }

    [Fact]
    public void NothingIsSentWhileTheGameIsBetweenSceneSteps()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.YesNo;
        g.Busy = true;
        for (var i = 0; i < 20; i++) Assert.Equal(LinkAct.Wait, g.Step(take).Act);
        g.Busy = false;
        Assert.Equal(LinkAct.Yes, g.Step(take).Act);
    }

    [Fact]
    public void AQuestionThatIsntTheLinksOwnIsLeftForThePlayer()
    {
        var g = new Game { Ours = false };
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.YesNo;
        var s = g.Step(take);
        Assert.NotEqual(LinkAct.Yes, s.Act);
        Assert.Contains("left for you", s.Failure);
    }

    [Fact]
    public void AMenuWithoutTheLinksEntryEndsItWithAReason()
    {
        var g = new Game { MenuHasOurs = false };
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.Menu;
        Assert.NotNull(g.Step(take).Failure);
    }

    [Fact]
    public void AHolderThatIsntThereEndsItSoon()
    {
        var g = new Game { Holder = false };
        var take = new LinkTake(Lift, g.T, g.At);
        var s = g.Until(take, LinkAct.Interact, 10);
        Assert.NotEqual(LinkAct.Interact, s.Act);
        Assert.Contains("isn't there", s.Failure);
        Assert.InRange(g.T, LinkTake.HolderWait, LinkTake.HolderWait + 1);
    }

    [Fact]
    public void ATalkThatOpensNothingIsTriedOnceMoreThenEndsIt()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        var again = g.Until(take, LinkAct.Interact, LinkTake.WindowWait + 1);
        Assert.Equal(LinkAct.Interact, again.Act);
        var end = g.Until(take, LinkAct.Interact, LinkTake.WindowWait + 1);
        Assert.NotNull(end.Failure);
        Assert.Equal(2, take.Tries);
    }

    [Fact]
    public void ATalkInsteadOfTheQuestionIsClickedThroughAndSaidToBeTheGamesNo()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(LinkAct.Interact, g.Until(take, LinkAct.Interact, LinkTake.WindowWait + 1).Act);
            g.Window = LinkWindow.Talk;
            Assert.Equal(LinkAct.SkipTalk, g.Step(take).Act);
            g.Window = LinkWindow.None;
        }
        var end = g.Until(take, LinkAct.Interact, LinkTake.WindowWait + 1);
        Assert.Contains("said no", end.Failure);
    }

    [Fact]
    public void ARideThatNeverComesIsTriedOnceMore()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.YesNo;
        g.Step(take);
        g.Window = LinkWindow.None;
        var again = g.Until(take, LinkAct.Interact, LinkTake.ArriveWait + 1);
        Assert.Equal(LinkAct.Interact, again.Act);
        g.Window = LinkWindow.YesNo;
        g.Step(take);
        g.Window = LinkWindow.None;
        var end = g.Until(take, LinkAct.Interact, LinkTake.ArriveWait + 1);
        Assert.NotNull(end.Failure);
    }

    [Fact]
    public void ALoadingScreenIsWaitedThroughAndCountsAsTheRide()
    {
        var shard = Lift with { Kind = LinkTableKind.HousingShard, Warp = 0, Stop = 2, Place = 102, From = new(0, 0, 0), To = new(5, 0, 5), NewInstance = true };
        var g = new Game { At = new(1, 0, 0) };
        var take = new LinkTake(shard, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.Aethernet;
        Assert.Equal(LinkAct.Pick, g.Step(take).Act);
        g.Window = LinkWindow.None;
        g.Loading = true;
        g.Run(take, 8);
        // The other half: its arrival lies near this one in the table's numbers, so only the loading screen tells it happened.
        g.Loading = false;
        g.At = new(5.5f, 0, 4);
        Assert.True(g.Step(take).Done);
    }

    [Fact]
    public void LandingSomewhereElseIsAFailureThatMarksTheLink()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.YesNo;
        g.Step(take);
        g.Window = LinkWindow.None;
        g.At = new Vector3(300, 0, 300);
        var s = g.Until(take, LinkAct.Interact, 5);
        Assert.Contains("elsewhere", s.Failure);
    }

    [Fact]
    public void AStepTheGameSideCouldntDoEndsItWithItsReason()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        take.Refused("The aethernet stop isn't attuned.");
        Assert.Equal("The aethernet stop isn't attuned.", g.Step(take).Failure);
    }

    [Fact]
    public void TheWholeTakeIsBounded()
    {
        var g = new Game { Occupied = true };
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        var s = g.Until(take, LinkAct.Interact, LinkTake.Limit + 2);
        Assert.NotNull(s.Failure);
        Assert.InRange(g.T, LinkTake.Limit, LinkTake.Limit + 1);
    }

    [Fact]
    public void ACosmolinerArrivesAnywhereNearItsStop()
    {
        // The game's data has no arrival point for a cosmoliner stop: its shard stands for it.
        var liner = Lift with { Kind = LinkTableKind.Cosmoliner, Warp = 0, Stop = 14, Place = 5459, Holder = new LinkHolder(LinkTrigger.Object, 2015062) };
        var g = new Game();
        var take = new LinkTake(liner, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.Menu;
        g.Step(take);
        g.Window = LinkWindow.None;
        g.At = liner.To + new Vector3(25, 0, 0);
        Assert.True(g.Step(take).Done);
    }
}
