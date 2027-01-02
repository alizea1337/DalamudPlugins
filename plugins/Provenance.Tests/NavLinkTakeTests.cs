using System;
using System.Linq;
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
    [Fact]
    public void SolutionNinePadsWorkWithoutHoldersOrDialoguesAndWaitForTheLanding()
    {
        var table = new LinkTable([], []);
        var pads = LinkOffer.Usable(ZoneLinks.Of(table, 1186), new LinkFacts { HolderMissing = _ => true }, default);
        Assert.Equal(6, pads.Count);
        Assert.Empty(ZoneLinks.Of(table, 1185));
        var east = Assert.Single(pads, p => p.From == new Vector3(146.6f, .55f, 5));
        Assert.Equal(new Vector3(220, 60.7f, 5), east.To);
        Assert.Contains(pads, p => p.From.X == 220 && p.From.Z == -5 && p.To.X == 146.6f);
        Assert.Contains(pads, p => p.From.Z == -117 && p.To.Z == -170);
        Assert.Contains(pads, p => p.From.Z == -170 && p.To.Z == -117);
        // The pair of half-size pads in the west, up and back down (the layout's own triggers and landings).
        Assert.Contains(pads, p => p.Id == 10611868 && p.From == new Vector3(-218.77f, 1.08f, -67.73f) && p.To == new Vector3(-224.55f, 36.1f, -73.54f));
        Assert.Contains(pads, p => p.Id == 10611881 && p.From == new Vector3(-228.07f, 36.1f, -70.04f) && p.To == new Vector3(-222.28f, 1.08f, -64.18f));
        var game = new Game { At = east.From, Holder = false };
        var take = new LinkTake(east, 0, game.At);
        Assert.Equal(LinkStep.Wait, game.Step(take));
        game.At = east.To - new Vector3(3, -3, 0);
        game.T = 3;
        Assert.Equal(LinkStep.Wait, game.Step(take));
        game.At = east.To;
        game.Busy = true;
        Assert.Equal(LinkStep.Wait, game.Step(take));
        game.Busy = false;
        Assert.True(game.Step(take).Done);
        var stuck = new LinkTake(east, 0, east.From);
        game.At = east.From;
        game.T = 16;
        Assert.True(game.Step(stuck).Bad);
    }

    [Fact]
    public void SolutionNinePadAllowsASettledOffsetButNotAPassOrTheReturnLane()
    {
        var east = Assert.Single(ZoneLinks.Of(new LinkTable([], []), 1186), p => p.Id == 10611851);
        var take = new LinkTake(east, 0, east.From);
        var game = new Game { At = east.To + new Vector3(3, 3, 3), T = 4, Holder = false };
        Assert.Equal(LinkStep.Wait, game.Step(take));
        game.T += .4;
        game.At -= Vector3.UnitX;
        Assert.Equal(LinkStep.Wait, game.Step(take));
        game.T += .4;
        game.Occupied = true;
        Assert.Equal(LinkStep.Wait, game.Step(take));
        game.Occupied = false;
        Assert.Equal(LinkStep.Wait, game.Step(take));
        game.T += .4;
        Assert.True(game.Step(take).Done);
        Assert.Contains("10611851", east.ToString());
        foreach (var offset in new[] { new Vector3(0, 0, -10), new Vector3(0, 6, 0) })
        {
            var missed = new LinkTake(east, 0, east.From);
            game.At = east.To + offset;
            game.T = 4;
            Assert.Equal(LinkStep.Wait, game.Step(missed));
            game.T = 5;
            Assert.Equal(LinkStep.Wait, game.Step(missed));
            game.T = 15;
            var failure = game.Step(missed);
            Assert.True(failure.Bad);
            Assert.Contains("elsewhere", failure.Failure);
        }
    }

    [Fact]
    public void SolutionNinePadLandingZoneEndsJustOutsideItsTolerance()
    {
        var lanes = ZoneLinks.Of(new LinkTable([], []), 1186).Where(l => l.Holder.Type == LinkTrigger.Pad).ToList();
        Assert.Equal(6, lanes.Count);
        foreach (var lane in lanes)
        {
            var within = lane.Id is 10611868 or 10611881 ? 3 : 5;
            Assert.True(lane.NearPadLanding(lane.To + new Vector3(within - .1f, 3.9f, 0)));
            Assert.False(lane.NearPadLanding(lane.To + new Vector3(within + .1f, 0, 0)));
            Assert.False(lane.NearPadLanding(lane.To + new Vector3(0, 0, -within - .1f)));
            Assert.False(lane.NearPadLanding(lane.To + new Vector3(0, 4.1f, 0)));
            // Another lane's landing is never this lane's.
            foreach (var other in lanes.Where(o => o.Id != lane.Id))
            {
                Assert.False(lane.NearPadLanding(other.To), $"{lane.Id} accepted the landing of {other.Id}");
                Assert.False(lane.NearPadLanding(other.From), $"{lane.Id} took the pad {other.Id} for its landing");
            }
        }
    }

    [Fact]
    public void SolutionNinePadLandingJustOutsideTheToleranceIsAMissedLane()
    {
        var east = Assert.Single(ZoneLinks.Of(new LinkTable([], []), 1186), p => p.Id == 10611851);
        var other = Assert.Single(ZoneLinks.Of(new LinkTable([], []), 1186), p => p.Id == 10611861);
        var game = new Game { Holder = false };
        foreach (var at in new[] { east.To + new Vector3(5.2f, 0, 0), east.To + new Vector3(0, 4.2f, 0), other.From })
        {
            var take = new LinkTake(east, 0, east.From);
            game.At = at;
            game.T = 4;
            Assert.Equal(LinkStep.Wait, game.Step(take));
            game.T = 5;
            Assert.Equal(LinkStep.Wait, game.Step(take));
            game.T = 15;
            var failure = game.Step(take);
            Assert.True(failure.Bad);
            Assert.Contains("elsewhere", failure.Failure);
        }
    }

    [Fact]
    public void SolutionNineLateLandingCanSettleAcrossTheDeadline()
    {
        var east = Assert.Single(ZoneLinks.Of(new LinkTable([], []), 1186), p => p.Id == 10611851);
        var take = new LinkTake(east, 0, east.From);
        var game = new Game { At = east.To + new Vector3(3, 0, 0), T = 14.9, Holder = false };
        Assert.Equal(LinkStep.Wait, game.Step(take));
        game.T = 15;
        Assert.Equal(LinkStep.Wait, game.Step(take));
        game.T = 15.2;
        Assert.True(game.Step(take).Done);
    }

    private const double Frame = 1 / 30.0;
    private const ulong HolderInstance = 42;

    private static readonly NavLink Lift = new(131092, 128, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), new Vector3(8, 40, 17), new Vector3(-10, 91, -16),
        131092, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");

    /// <summary>The game as the take sees it, and what it was told to do.</summary>
    private sealed class Game
    {
        public double T;
        public Vector3 At = new(8, 40, 15);
        public bool Loading, Busy, Holder = true, Occupied, Fighting;
        public LinkWindow Window;
        public bool Ours = true, MenuHasOurs = true, AcceptsInteraction = true, ListHasDestination;
        public ulong SceneActor = HolderInstance, TargetActor = HolderInstance;

        public LinkSense See() => new(T, At, Loading, Busy, Holder, Window, Ours, MenuHasOurs, Occupied, Fighting, SceneActor, TargetActor, ListHasDestination);

        public LinkStep Step(LinkTake take)
        {
            var s = take.Tick(See());
            if (s.Act == LinkAct.Interact) take.InteractionResult(HolderInstance, AcceptsInteraction);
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
    public void The_first_clear_frame_keeps_the_time_remaining_to_find_the_holder()
    {
        var g = new Game { Holder = false };
        var take = new LinkTake(Lift, 0, g.At);
        g.Step(take);
        g.T = 1;
        g.Busy = true;
        g.Step(take);
        g.T = 40;
        g.Busy = false;
        Assert.Null(g.Step(take).Failure);
        g.Holder = true;
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_second_interaction_keeps_its_window_and_arrival_time_across_a_scene(bool answered)
    {
        var g = new Game();
        var take = new LinkTake(Lift, 0, g.At);
        g.Step(take);
        Assert.Equal(LinkAct.Interact, g.Until(take, LinkAct.Interact, LinkTake.WindowWait + 1).Act);
        if (answered)
        {
            g.Window = LinkWindow.YesNo;
            Assert.Equal(LinkAct.Yes, g.Step(take).Act);
            g.Window = LinkWindow.None;
        }
        g.Busy = true;
        g.Step(take);
        g.T += LinkTake.ArriveWait + 2;
        g.Busy = false;
        Assert.Equal(LinkStep.Wait, g.Step(take));
        if (answered) g.At = Lift.To;
        else g.Window = LinkWindow.YesNo;
        var next = g.Step(take);
        if (answered) Assert.True(next.Done);
        else Assert.Equal(LinkAct.Yes, next.Act);
    }

    [Theory]
    [InlineData(LinkWindow.Menu, LinkAct.Choose)]
    [InlineData(LinkWindow.YesNo, LinkAct.Yes)]
    [InlineData(LinkWindow.Talk, LinkAct.SkipTalk)]
    public void AWindowStillClosingIsNotClickedOnEveryFrame(LinkWindow window, LinkAct act)
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Window = window;
        Assert.Equal(act, g.Step(take).Act);
        // Nor is a menu that loses its entries while it closes a menu without the link's entry.
        g.MenuHasOurs = false;
        for (var i = 0; i < 6; i++) Assert.Equal(LinkStep.Wait, g.Step(take));
        // Still there half a second later: the click was lost.
        g.MenuHasOurs = true;
        g.T += 0.3;
        Assert.Equal(act, g.Step(take).Act);
        // Closed and another of the same kind opened: answered at once.
        g.Window = LinkWindow.None;
        g.Step(take);
        g.Window = window;
        Assert.Equal(act, g.Step(take).Act);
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
    public void A_talk_the_game_refused_is_tried_again_before_the_trip_counts_as_stuck()
    {
        // A refused talk opens nothing, so waiting the window's full time for it only lets the trip's stuck watch end the take.
        var g = new Game { AcceptsInteraction = false };
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.AcceptsInteraction = true;
        var asked = g.T;
        Assert.Equal(LinkAct.Interact, g.Until(take, LinkAct.Interact, 4).Act);
        // The trip's stuck watch ended the take about 5 s after a refused talk (cosmoliner log, 2026-12-08).
        Assert.InRange(g.T - asked, LinkTake.RefusedWait, 4);
    }

    [Fact]
    public void A_holder_that_keeps_refusing_ends_the_take_as_passing_not_as_a_bad_link()
    {
        // A refusal says the character couldn't talk just then (still getting off the mount, a short lock): the link stays offered.
        var g = new Game { AcceptsInteraction = false };
        var take = new LinkTake(Lift, g.T, g.At);
        var s = g.Step(take);
        for (var end = g.T + 10; g.T < end && s.Failure == null; ) s = g.Step(take);
        Assert.NotNull(s.Failure);
        Assert.False(s.Bad);
        Assert.True(s.Retryable);
        Assert.True(s.HolderRefused);
    }

    [Fact]
    public void A_talk_that_was_taken_once_then_refused_is_not_a_refusing_holder()
    {
        // Accepted first and nothing opened: the link's own failure, as before, even if the second talk was refused.
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.AcceptsInteraction = false;
        var s = g.Step(take);
        for (var end = g.T + 20; g.T < end && s.Failure == null; ) s = g.Step(take);
        Assert.True(s.Bad);
        Assert.False(s.HolderRefused);
    }

    [Fact]
    public void NothingIsSentWhileTheGameIsBetweenSceneSteps()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        g.Busy = true;
        Assert.Equal(LinkAct.Wait, g.Step(take).Act);
        g.Busy = false;
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Window = LinkWindow.YesNo;
        g.Busy = true;
        for (var i = 0; i < 20; i++) Assert.Equal(LinkAct.Wait, g.Step(take).Act);
        g.Busy = false;
        Assert.Equal(LinkAct.Yes, g.Step(take).Act);
    }

    [Fact]
    public void AnotherQuestionIsLeftForThePlayerAndTheLinkGoesOnOnceItIsGone()
    {
        var g = new Game { Ours = false };
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.YesNo;
        for (var i = 0; i < 60; i++)
        {
            var s = g.Step(take);
            Assert.Equal(LinkAct.Wait, s.Act);
            Assert.Null(s.Failure);
        }
        // The player answered it (a party invite): the link's own question comes next.
        g.Window = LinkWindow.YesNo;
        g.Ours = true;
        Assert.Equal(LinkAct.Yes, g.Step(take).Act);
    }

    [Fact]
    public void A_yes_the_game_held_back_is_asked_for_again_and_starts_no_wait_for_the_ride()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Window = LinkWindow.YesNo;
        Assert.Equal(LinkAct.Yes, g.Step(take).Act);
        take.NotYet();
        Assert.Equal(LinkAct.Yes, g.Until(take, LinkAct.Yes, 0.5).Act);
        take.NotYet();
        // Closed before its Yes could be clicked: the holder is talked to again, not waited for as a ride under way.
        g.Window = LinkWindow.None;
        Assert.Equal(LinkAct.Interact, g.Until(take, LinkAct.Interact, 7).Act);
    }

    [Fact]
    public void A_question_closing_with_its_yes_greyed_after_the_answer_keeps_the_wait_for_the_ride()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Window = LinkWindow.YesNo;
        Assert.Equal(LinkAct.Yes, g.Step(take).Act); // clicked: the ride is on its way
        Assert.Equal(LinkAct.Yes, g.Until(take, LinkAct.Yes, 0.5).Act);
        take.NotYet();
        g.Window = LinkWindow.None;
        // Longer than a talk that opened nothing is given.
        var answered = g.T;
        while (g.T < answered + 30) Assert.Equal(LinkStep.Wait, g.Step(take));
        g.At = Lift.To;
        Assert.True(g.Until(take, LinkAct.Interact, 1).Done);
    }

    [Fact]
    public void AnotherQuestionLeftUpEndsItAsInterruptedNotAsABadLink()
    {
        var g = new Game { Ours = false };
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.YesNo;
        var s = g.Until(take, LinkAct.Yes, LinkTake.ForeignWait + 2);
        Assert.NotEqual(LinkAct.Yes, s.Act);
        Assert.Contains("left for you", s.Failure);
        Assert.False(s.Bad);
        Assert.True(s.Retryable);
        Assert.InRange(g.T, LinkTake.ForeignWait, LinkTake.ForeignWait + 1);
    }

    [Theory]
    [InlineData(LinkWindow.Menu, true)]
    [InlineData(LinkWindow.Menu, false)]
    [InlineData(LinkWindow.Talk, false)]
    [InlineData(LinkWindow.Aethernet, false)]
    [InlineData(LinkWindow.YesNo, false)]
    public void AWindowBeforeOrAfterARefusedInteractionIsLeftForThePlayer(LinkWindow window, bool hasEntry)
    {
        var g = new Game { Window = window, MenuHasOurs = hasEntry, AcceptsInteraction = false };
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Wait, g.Step(take).Act);
        g.Window = LinkWindow.None;
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Window = window;
        Assert.Equal(LinkAct.Wait, g.Step(take).Act);
        g.T += LinkTake.ForeignWait + Frame;
        var timeout = g.Step(take);
        Assert.Equal(LinkAct.Wait, timeout.Act);
        Assert.True(timeout.Retryable);
        Assert.False(timeout.Bad);
    }

    [Theory]
    [InlineData(LinkTableKind.Teleporter, 0u, 0u)]
    [InlineData(LinkTableKind.Ferry, 2u, 102u)]
    [InlineData(LinkTableKind.Shard, 0u, 102u)]
    [InlineData(LinkTableKind.HousingShard, 2u, 0u)]
    [InlineData(LinkTableKind.Cosmoliner, 2u, 0u)]
    public void TheAethernetListNeedsAValidNetworkDestinationEvenAfterInteraction(LinkTableKind kind, uint stop, uint place)
    {
        var link = Lift with { Kind = kind, Stop = stop, Place = place };
        var g = new Game();
        var take = new LinkTake(link, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Window = LinkWindow.Aethernet;
        Assert.Equal(LinkAct.Wait, g.Step(take).Act);
        g.T += LinkTake.ForeignWait + Frame;
        Assert.True(g.Step(take).Retryable);
    }

    [Fact]
    public void AnAcceptedRideCanHideItsHolderWhileTheQuestionAndBoardingContinue()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Holder = false;
        g.SceneActor = g.TargetActor = 0;
        g.T += LinkTake.HolderWait + Frame;
        g.Window = LinkWindow.YesNo;
        Assert.Equal(LinkAct.Yes, g.Step(take).Act);
        g.Window = LinkWindow.None;
        g.T += LinkTake.ArriveWait / 2;
        Assert.Equal(LinkStep.Wait, g.Step(take));
        g.At = Lift.To;
        Assert.True(g.Step(take).Done);
    }

    [Theory]
    [InlineData(LinkWindow.Talk, 99ul, HolderInstance)]
    [InlineData(LinkWindow.Menu, 99ul, HolderInstance)]
    [InlineData(LinkWindow.YesNo, 99ul, HolderInstance)]
    [InlineData(LinkWindow.Talk, 0ul, 99ul)]
    [InlineData(LinkWindow.Menu, 0ul, 99ul)]
    [InlineData(LinkWindow.Talk, 0xE0000000ul, 0ul)]
    [InlineData(LinkWindow.Menu, 0ul, 0xE0000000ul)]
    public void TheLinkLeavesAnotherOrUnidentifiedActorsDialogueOpenAfterContact(LinkWindow window, ulong sceneActor, ulong targetActor)
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Window = window;
        g.SceneActor = sceneActor;
        g.TargetActor = targetActor;
        g.Holder = false;
        g.MenuHasOurs = false;
        Assert.Equal(LinkAct.Wait, g.Step(take).Act);
        g.T += LinkTake.ForeignWait + Frame;
        Assert.True(g.Step(take).Retryable);
    }

    [Theory]
    [InlineData(HolderInstance, 99ul)]
    [InlineData(0xE0000000ul, HolderInstance)]
    public void TheSceneHolderOrTheStillSelectedHolderMayContinueItsTalk(ulong sceneActor, ulong targetActor)
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Holder = false;
        g.SceneActor = sceneActor;
        g.TargetActor = targetActor;
        g.Window = LinkWindow.Talk;
        Assert.Equal(LinkAct.SkipTalk, g.Step(take).Act);
    }

    [Fact]
    public void AnAethernetListWithoutActorsNeedsTheActualDestinationBeforeItMayBeUsed()
    {
        var link = Lift with { Kind = LinkTableKind.HousingShard, Warp = 0, Stop = 2, Place = 102 };
        var g = new Game();
        var take = new LinkTake(link, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.Window = LinkWindow.Aethernet;
        g.SceneActor = g.TargetActor = 0;
        Assert.Equal(LinkAct.Wait, g.Step(take).Act);
        g.ListHasDestination = true;
        Assert.Equal(LinkAct.Pick, g.Step(take).Act);
    }

    [Fact]
    public void AMenuWithoutTheLinksEntryIsClosedAndNotHeldAgainstTheLink()
    {
        var g = new Game { MenuHasOurs = false };
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.Menu;
        var s = g.Step(take);
        Assert.Equal(LinkAct.CloseMenu, s.Act);
        Assert.Contains("entry", s.Failure);
        Assert.False(s.Bad);
        // Said as such, for the session's count of entries never found.
        Assert.True(s.EntryMissing);
        Assert.False(s.Retryable);
    }

    [Fact]
    public void ALinkIsNeverStartedInAFightAndAFightEndsItAsInterrupted()
    {
        var g = new Game { Fighting = true };
        var take = new LinkTake(Lift, g.T, g.At);
        var s = g.Step(take);
        Assert.NotEqual(LinkAct.Interact, s.Act);
        Assert.False(s.Bad);
        Assert.True(s.Retryable);

        var h = new Game();
        var later = new LinkTake(Lift, h.T, h.At);
        Assert.Equal(LinkAct.Interact, h.Step(later).Act);
        h.Window = LinkWindow.Menu;
        h.Fighting = true;
        var mid = h.Step(later);
        Assert.NotEqual(LinkAct.Choose, mid.Act);
        Assert.NotNull(mid.Failure);
        Assert.False(mid.Bad);
    }

    [Fact]
    public void ArrivingDuringAScenesIsDoneOnlyOnceTheSceneIsOver()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.YesNo;
        g.Step(take);
        g.Window = LinkWindow.None;
        g.Occupied = true;
        g.At = Lift.To;
        for (var i = 0; i < 90; i++) Assert.False(g.Step(take).Done);
        g.Occupied = false;
        Assert.True(g.Step(take).Done);
    }

    [Fact]
    public void Busy_scenes_before_and_after_the_ride_have_separate_allowances()
    {
        var g = new Game { Busy = true };
        var take = new LinkTake(Lift, 0, g.At);
        Assert.Equal(LinkStep.Wait, g.Step(take));
        g.T = 40;
        g.At = Lift.To + 11 * Vector3.UnitY;
        Assert.Equal(LinkStep.Wait, g.Step(take));
        g.T = 61;
        Assert.Equal(LinkStep.Wait, g.Step(take));
        g.At = Lift.To;
        Assert.True(g.Step(take).Done);
    }

    [Fact]
    public void A_busy_scene_at_the_destination_allows_an_unoccupied_arrival()
    {
        var g = new Game { Busy = true };
        var take = new LinkTake(Lift, 0, g.At);
        Assert.Equal(LinkStep.Wait, g.Step(take));
        g.T = 40;
        g.At = Lift.To;
        Assert.True(g.Step(take).Done);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_busy_scene_and_a_window_share_the_post_ride_allowance(bool foreignWindow)
    {
        var g = new Game();
        var take = new LinkTake(Lift, 0, g.At);
        g.Step(take);
        g.T = 1;
        g.At = Lift.To + 11 * Vector3.UnitX;
        g.Busy = true;
        Assert.Equal(LinkStep.Wait, g.Step(take));
        g.T = 41;
        if (foreignWindow)
        {
            g.At = Lift.To;
            g.Window = LinkWindow.Talk;
            g.SceneActor = 99;
            Assert.Equal(LinkStep.Wait, g.Step(take));
            g.Busy = false;
        }
        g.T = 60;
        Assert.Equal(LinkStep.Wait, g.Step(take));
        g.T = 61;
        var timeout = g.Step(take);
        Assert.NotNull(timeout.Failure);
        Assert.True(timeout.Retryable);
        Assert.False(timeout.Bad);
        Assert.Equal(foreignWindow, timeout.LeftForPlayer);
    }

    [Fact]
    public void ASceneThatNeverEndsAtTheFarEndIsBounded()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        g.Step(take);
        g.Window = LinkWindow.YesNo;
        g.Step(take);
        g.Window = LinkWindow.None;
        g.Occupied = true;
        g.At = Lift.To;
        var s = g.Until(take, LinkAct.Interact, LinkTake.SceneWait + 2);
        Assert.NotNull(s.Failure);
        Assert.False(s.Bad);
    }

    [Fact]
    public void AForeignDialogueAtArrivalStaysWithThePlayerAfterTheSceneTimesOut()
    {
        var g = new Game();
        var take = new LinkTake(Lift, g.T, g.At);
        Assert.Equal(LinkAct.Interact, g.Step(take).Act);
        g.At = Lift.To;
        g.Window = LinkWindow.Talk;
        g.SceneActor = 99;
        Assert.Equal(LinkStep.Wait, g.Step(take));
        g.T += LinkTake.SceneWait + Frame;
        Assert.True(g.Step(take).LeftForPlayer);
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
        // This character's quest or fare: another character may still take it.
        Assert.True(end is { Bad: true, ForCharacter: true });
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
        Assert.Equal(LinkStep.Wait, g.Step(take));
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
        take.Refused("The aethernet stop isn't attuned.", bad: true);
        var s = g.Step(take);
        Assert.Equal("The aethernet stop isn't attuned.", s.Failure);
        Assert.True(s.Bad);
    }

    [Fact]
    public void TheLinksOwnFailuresMarkItBad()
    {
        var g = new Game { Holder = false };
        Assert.True(g.Until(new LinkTake(Lift, g.T, g.At), LinkAct.Interact, 10).Bad);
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

public class NavLinkMenuMissesTests
{
    [Fact]
    public void A_link_taken_since_starts_its_count_afresh()
    {
        var misses = new MenuMisses();
        Assert.False(misses.Missed(131092));
        misses.Forget(131092);
        Assert.False(misses.Missed(131092));
    }

    [Fact]
    public void AMenuEntryNotFoundTwiceInASessionMakesTheLinkBadOnceItsMissedASecondTime()
    {
        var misses = new MenuMisses();
        Assert.False(misses.Missed(131092));
        Assert.False(misses.Missed(131093));
        Assert.True(misses.Missed(131092));
        // A new session (or character) starts afresh.
        misses.Clear();
        Assert.False(misses.Missed(131092));
    }
}
