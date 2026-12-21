using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class TalkArrivalTests
{
    [Fact]
    public void WithinTheTripsReachButTheGameSaysNoTheWalkGoesOn()
    {
        // Antoinaut behind the inn's counter: 3.5 yalms from him, the way still running on to 2.2.
        Assert.Equal(ReachStep.WalkOn, TalkArrival.Next(inReach: false, walked: true, walkingOn: true, closedIn: false));
    }

    [Fact]
    public void TheGameSayingYesEndsTheWalkThere()
        => Assert.Equal(ReachStep.Stop, TalkArrival.Next(inReach: true, walked: true, walkingOn: true, closedIn: false));

    [Fact]
    public void WithoutTheGamesCheckTheTripsOwnReachDecides()
        => Assert.Equal(ReachStep.Stop, TalkArrival.Next(inReach: null, walked: true, walkingOn: true, closedIn: false));

    [Fact]
    public void AlreadyWithinReachAtTheStartAWalkIsAskedFor()
        => Assert.Equal(ReachStep.WalkOn, TalkArrival.Next(inReach: false, walked: false, walkingOn: false, closedIn: false));

    [Fact]
    public void TheWalkOverStillOutOfReachItClosesInOnceThenStops()
    {
        Assert.Equal(ReachStep.CloseIn, TalkArrival.Next(inReach: false, walked: true, walkingOn: false, closedIn: false));
        Assert.Equal(ReachStep.WalkOn, TalkArrival.Next(inReach: false, walked: true, walkingOn: true, closedIn: true));
        Assert.Equal(ReachStep.Stop, TalkArrival.Next(inReach: false, walked: true, walkingOn: false, closedIn: true));
    }
}

public class TalkTriesTests
{
    private static readonly DateTime T0 = new(2026, 11, 30, 8, 47, 2, DateTimeKind.Utc);
    private const ulong Antoinaut = 0x4000_1234;
    private static readonly Vector3 Counter = new(24, -8, 103.5f);

    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void ARefusedClickIsNotRepeatedFromTheSameSpotTheCharacterStepsNearerInstead()
    {
        var t = new TalkTries();
        Assert.Equal(TalkMove.Click, t.Next(At(0), Antoinaut, Counter, stepRunning: false).Move);
        t.Clicked(At(0), Antoinaut, Counter);
        t.Seen(At(0.1), TalkTries.UnableFromHere);

        var next = t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        Assert.Equal(TalkMove.Step, next.Move);
        Assert.True(next.Within > 0);
    }

    [Fact]
    public void RefusedForSightWithinTheGamesReachItClicksOnceMoreWithoutTheSightCheckThenStepsAsBefore()
    {
        // Ferreol, 2026-12-14: "unable from this location" at 1.9 yalms, the game's own reach check saying in reach.
        var t = new TalkTries();
        Refused(t, 0, Counter);

        // Not straight away: the gap between clicks holds.
        Assert.Equal(TalkMove.Wait, t.Next(At(0.5), Antoinaut, Counter, stepRunning: false, clickBlind: true).Move);
        var blind = t.Next(At(1.1), Antoinaut, Counter, stepRunning: false, clickBlind: true);
        Assert.Equal(TalkMove.Click, blind.Move);
        Assert.True(blind.NoSight);

        // Refused that way too: the steps follow as before, and no second click without the check.
        t.Clicked(At(1.1), Antoinaut, Counter, noSight: true);
        t.Seen(At(1.2), TalkTries.UnableFromHere);
        Assert.Equal(TalkMove.Step, t.Next(At(2.2), Antoinaut, Counter, stepRunning: false, clickBlind: true).Move);
    }

    [Fact]
    public void WithoutLeaveToClickBlindARefusalForSightStepsAsBefore()
    {
        // A gathering node, or out of the game's reach: never without the sight check.
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.Equal(TalkMove.Step, t.Next(At(1.5), Antoinaut, Counter, stepRunning: false, clickBlind: false).Move);
    }

    [Fact]
    public void AClickTheGameDidNotTakeWithNoWordIsTriedOnceWithoutTheSightCheck()
    {
        // Ul'dah's aetheryte, 6.7 yalms below it after a teleport: six clicks, none taken, no refusal heard.
        var t = new TalkTries();
        Assert.Equal(TalkMove.Click, t.Next(At(0), Antoinaut, Counter, stepRunning: false, clickBlind: true).Move);
        t.Clicked(At(0), Antoinaut, Counter);
        t.NotTaken();

        var blind = t.Next(At(1.5), Antoinaut, Counter, stepRunning: false, clickBlind: true);
        Assert.Equal(TalkMove.Click, blind.Move);
        Assert.True(blind.NoSight);
        t.Clicked(At(1.5), Antoinaut, Counter, noSight: true);
        t.NotTaken();

        // Only once for the target.
        var again = t.Next(At(3), Antoinaut, Counter, stepRunning: false, clickBlind: true);
        Assert.Equal(TalkMove.Click, again.Move);
        Assert.False(again.NoSight);
    }

    [Theory]
    [InlineData(TalkTries.TooFar)]
    [InlineData(TalkTries.TooFarBelow)]
    public void AClickRefusedForDistanceIsNeverTriedWithoutTheSightCheck(uint refusal)
    {
        var t = new TalkTries();
        Assert.Equal(TalkMove.Click, t.Next(At(0), Antoinaut, Counter, stepRunning: false, clickBlind: true).Move);
        t.Clicked(At(0), Antoinaut, Counter);
        t.NotTaken();
        t.Seen(At(0.1), refusal);
        var next = t.Next(At(1.5), Antoinaut, Counter, stepRunning: false, clickBlind: true);
        Assert.Equal(TalkMove.Step, next.Move);
        Assert.False(next.NoSight);
    }

    [Fact]
    public void TheClickWithoutTheSightCheckIsOncePerTargetEvenWhenItsTriesStartAgain()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.True(t.Next(At(1.5), Antoinaut, Counter, stepRunning: false, clickBlind: true).NoSight);
        t.Clicked(At(1.5), Antoinaut, Counter, noSight: true);
        t.Seen(At(1.6), TalkTries.UnableFromHere);

        // Another target in between starts the tries afresh; back at the first one, no second click without the check.
        Assert.Equal(TalkMove.Click, t.Next(At(3), 0x4000_9999, Counter, stepRunning: false).Move);
        Refused(t, 5, Counter);
        var again = t.Next(At(6.5), Antoinaut, Counter, stepRunning: false, clickBlind: true);
        Assert.False(again.NoSight);
        Assert.Equal(TalkMove.Step, again.Move);

        // Much later it may be tried once more.
        Refused(t, 200, Counter + new Vector3(5, 0, 0));
        Assert.True(t.Next(At(201.5), Antoinaut, Counter + new Vector3(5, 0, 0), stepRunning: false, clickBlind: true).NoSight);
    }

    [Fact]
    public void TheOneClickWithoutTheSightCheckIsUsedOnlyWhenItGoesOut()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.Equal(TalkMove.Wait, t.Next(At(0.5), Antoinaut, Counter, stepRunning: false, clickBlind: true).Move);
        // The game is busy for a moment when the click is due: an ordinary click goes out, and the click without the check is kept.
        var due = t.Next(At(1.5), Antoinaut, Counter, stepRunning: false, clickBlind: false);
        Assert.Equal(TalkMove.Click, due.Move);
        Assert.False(due.NoSight);
        t.Clicked(At(1.5), Antoinaut, Counter);
        t.Seen(At(1.6), TalkTries.UnableFromHere);
        Assert.True(t.Next(At(3), Antoinaut, Counter, stepRunning: false, clickBlind: true).NoSight);
    }

    [Fact]
    public void OnTheMountOrMovedOffTheRefusedSpotTheClickKeepsTheSightCheck()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.False(t.Next(At(1.5), Antoinaut, Counter, stepRunning: false, clickBlind: true, mounted: true).NoSight);

        var u = new TalkTries();
        Refused(u, 0, Counter);
        Assert.Equal(TalkMove.Wait, u.Next(At(0.5), Antoinaut, Counter, stepRunning: false, clickBlind: true).Move);
        Assert.False(u.Next(At(1.5), Antoinaut, Counter + new Vector3(1, 0, 0), stepRunning: false, clickBlind: true).NoSight);
    }

    [Fact]
    public void AnOrdinaryClickKeepsTheSightCheck()
        => Assert.False(new TalkTries().Next(At(0), Antoinaut, Counter, stepRunning: false, clickBlind: true).NoSight);

    /// <summary>Clicks once, and the game answers with the refusal.</summary>
    private static void Refused(TalkTries t, double seconds, Vector3 from)
    {
        Assert.Equal(TalkMove.Click, t.Next(At(seconds), Antoinaut, from, stepRunning: false).Move);
        t.Clicked(At(seconds), Antoinaut, from);
        t.Seen(At(seconds + 0.1), TalkTries.UnableFromHere);
    }

    [Fact]
    public void CancellingAnInteractionOnlyClearsItsOwnCorrectiveWalk()
    {
        var guard = new TalkTries();
        Refused(guard, 0, Counter);
        Assert.Equal(TalkMove.Step, guard.Next(At(1), Antoinaut, Counter, stepRunning: false).Move);
        Assert.False(guard.CancelStep(Antoinaut + 1));
        Assert.Equal(TalkMove.Wait, guard.Next(At(2), Antoinaut, Counter, stepRunning: true).Move);
        Assert.True(guard.CancelStep(Antoinaut));
        Assert.False(guard.CancelStep(Antoinaut));
        Assert.Equal(TalkMove.Click, guard.Next(At(3), Antoinaut, Counter, stepRunning: false).Move);
    }

    [Fact]
    public void AStepNearerCanBeEndedWithoutKnowingWhoseItIs()
    {
        // A visit that ends (stopped, failed) without its NPC at hand still ends the step under way, once.
        var guard = new TalkTries();
        Assert.False(guard.CancelStep());
        Refused(guard, 0, Counter);
        Assert.Equal(TalkMove.Step, guard.Next(At(1), Antoinaut, Counter, stepRunning: false).Move);
        Assert.True(guard.CancelStep());
        Assert.False(guard.CancelStep());
    }

    [Fact]
    public void ARefusedInteractionWaitsForAnotherWalkAndLeavesItRunningOnTimeout()
    {
        var guard = new TalkTries();
        Refused(guard, 0, Counter);
        Assert.Equal(TalkMove.Wait, guard.Next(At(2), Antoinaut, Counter, stepRunning: false, otherWalkRunning: true).Move);
        Assert.Equal(TalkMove.Step, guard.Next(At(3), Antoinaut, Counter, stepRunning: false).Move);
        Assert.Equal(TalkMove.Wait, guard.Next(At(4), Antoinaut, Counter, stepRunning: false, otherWalkRunning: true).Move);
        Assert.Equal(TalkMove.GiveUp, guard.Next(At(13), Antoinaut, Counter, stepRunning: false, otherWalkRunning: true).Move);
    }

    [Fact]
    public void NeverMoreThanOneClickASecond()
    {
        var t = new TalkTries();
        t.Clicked(At(0), Antoinaut, Counter);
        Assert.Equal(TalkMove.Wait, t.Next(At(0.5), Antoinaut, Counter, stepRunning: false).Move);
        Assert.Equal(TalkMove.Click, t.Next(At(1.0), Antoinaut, Counter, stepRunning: false).Move);
    }

    [Fact]
    public void AClickNobodyRefusedMayBeTriedAgainFromTheSameSpot()
    {
        var t = new TalkTries();
        t.Clicked(At(0), Antoinaut, Counter);
        Assert.Equal(TalkMove.Click, t.Next(At(1.5), Antoinaut, Counter, stepRunning: false).Move);
    }

    [Fact]
    public void ARefusalLongAfterTheClickIsNotItsAnswer()
    {
        var t = new TalkTries();
        t.Clicked(At(0), Antoinaut, Counter);
        t.Seen(At(5), TalkTries.UnableFromHere);
        Assert.Equal(TalkMove.Click, t.Next(At(5.5), Antoinaut, Counter, stepRunning: false).Move);
    }

    [Fact]
    public void OtherMessagesAreNoRefusal()
    {
        var t = new TalkTries();
        t.Clicked(At(0), Antoinaut, Counter);
        t.Seen(At(0.1), 563);
        Assert.Equal(TalkMove.Click, t.Next(At(1.5), Antoinaut, Counter, stepRunning: false).Move);
    }

    [Fact]
    public void WhileTheStepRunsNoClickAndATooLongStepIsStopped()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.Equal(TalkMove.Step, t.Next(At(1.5), Antoinaut, Counter, stepRunning: false).Move);
        Assert.Equal(TalkMove.Wait, t.Next(At(3), Antoinaut, Counter, stepRunning: true).Move);
        Assert.Equal(TalkMove.StopStep, t.Next(At(11), Antoinaut, Counter, stepRunning: true).Move);
    }

    [Fact]
    public void TheFirstSteeringObservationStillGetsEightSecondsWhenTheCallerMissedPlanning()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.Equal(TalkMove.Step, t.Next(At(1), Antoinaut, Counter, stepRunning: false).Move);
        Assert.Equal(TalkMove.Wait, t.Next(At(20), Antoinaut, Counter, stepRunning: true).Move);
        Assert.Equal(TalkMove.StopStep, t.Next(At(28), Antoinaut, Counter, stepRunning: true).Move);
    }

    [Fact]
    public void AnExpiredMapLetsTheNextRefusalTryTheSameStepAndReachTheTarget()
    {
        var guard = new TalkTries();
        Refused(guard, 0, Counter);
        var first = guard.Next(At(1), Antoinaut, Counter, stepRunning: false);
        Assert.Equal(TalkMove.Step, first.Move);
        Assert.Equal(TalkMove.Wait, guard.Next(At(20), Antoinaut, Counter, stepRunning: true, waitingForMap: true).Move);

        var failure = new NavFailure("The map for this route is still being checked.", Retryable: true, MapRequest: 7);
        Assert.Equal(TalkMove.Click, guard.Next(At(21), Antoinaut, Counter, stepRunning: false,
            stepFailure: failure.Text, stepMapExpired: failure.MapExpiredFor(7)).Move);
        Assert.Null(guard.GivenUp(Antoinaut, Counter, At(21)));
        guard.Clicked(At(21), Antoinaut, Counter);
        guard.Seen(At(21.1), TalkTries.UnableFromHere);
        Assert.Equal(first, guard.Next(At(22), Antoinaut, Counter, stepRunning: false));
        Assert.Equal(TalkMove.Click, guard.Next(At(24), Antoinaut, Counter + Vector3.UnitX, stepRunning: false).Move);
    }

    [Fact]
    public void ASecondMapExpiryAtTheSameTargetGivesUpWithTheMapReason()
    {
        var guard = new TalkTries();
        const string reason = "The map for this route is still being checked.";
        Refused(guard, 0, Counter);
        var first = guard.Next(At(1), Antoinaut, Counter, stepRunning: false);
        Assert.Equal(TalkMove.Step, first.Move);
        Assert.Equal(TalkMove.Click, guard.Next(At(21), Antoinaut, Counter, false, reason, stepMapExpired: true).Move);
        Refused(guard, 22, Counter);
        Assert.Equal(first, guard.Next(At(23), Antoinaut, Counter, stepRunning: false));
        var second = guard.Next(At(43), Antoinaut, Counter, false, reason, stepMapExpired: true);
        Assert.Equal(TalkMove.GiveUp, second.Move);
        Assert.Contains(reason, second.Reason);
        Assert.Equal(second.Reason, guard.GivenUp(Antoinaut, Counter, At(44)));
    }

    [Fact]
    public void TheCorrectiveWalkGetsItsMovementAllowanceAfterItsMapWait()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.Equal(TalkMove.Step, t.Next(At(1), Antoinaut, Counter, stepRunning: false).Move);
        Assert.Equal(TalkMove.Wait, t.Next(At(2), Antoinaut, Counter, stepRunning: true, waitingForMap: true).Move);
        Assert.Equal(TalkMove.Wait, t.Next(At(20), Antoinaut, Counter, stepRunning: true, waitingForMap: true).Move);
        Assert.Equal(TalkMove.Wait, t.Next(At(23), Antoinaut, Counter, stepRunning: true).Move);
        Assert.Equal(TalkMove.Wait, t.Next(At(30), Antoinaut, Counter, stepRunning: true).Move);
        Assert.Equal(TalkMove.Click, t.Next(At(30.5), Antoinaut, Counter + Vector3.UnitX, stepRunning: false).Move);
    }

    [Fact]
    public void TheOwnedStepCanFinishItsPartialMapQueryBeforeItsEightSecondsOfMovement()
    {
        var guard = new TalkTries();
        var driver = new TripDriver();
        Refused(guard, 0, Counter);
        Assert.Equal(TalkMove.Step, guard.Next(At(1), Antoinaut, Counter, stepRunning: false).Move);
        var request = new TripRequest(Counter, Counter + 4 * Vector3.UnitX, 1, false, false, false, false, false);
        driver.Go(request, 132, 1);
        var owned = driver.ActiveRequest;
        TalkMove Observe(double seconds, bool mapWait = false)
            => guard.Next(At(seconds), Antoinaut, Counter, stepRunning: owned.HasValue && owned == driver.ActiveRequest,
                waitingForMap: mapWait, pathfinding: driver.Pathfinding).Move;

        Assert.Equal(TalkMove.Wait, Observe(20, mapWait: true));
        Assert.Equal(TalkMove.Wait, Observe(21));
        Assert.Equal(TalkMove.Wait, Observe(31)); // Ten seconds into the ground query.
        Assert.True(driver.PlannedFor(request, new TripPlan([new TripLeg(LegKind.Walk, [request.From, request.To])],
            false, "", null), driver.Trip!.InitialPlanWindow, 32, out _, inAir: false));
        Assert.False(driver.Pathfinding);
        Assert.Equal(TalkMove.Wait, Observe(32));
        Assert.Equal(TalkMove.Wait, Observe(39.9));
        Assert.Equal(TalkMove.StopStep, Observe(40));
    }

    [Fact]
    public void AStepThatFliesAndLandsIsNeverStoppedInTheAirItsTripBoundsIt()
    {
        // Stopped in the air, the mount would come down wherever it is (the roof beside the NPC): its landing ends it.
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.Equal(TalkMove.Step, t.Next(At(1.5), Antoinaut, Counter, stepRunning: false).Move);
        Assert.Equal(TalkMove.Wait, t.Next(At(1.5 + 30), Antoinaut, Counter, stepRunning: true, stepLanding: true).Move);
        // Down and walking the rest: its patience counts again from there.
        Assert.Equal(TalkMove.Wait, t.Next(At(1.5 + 31), Antoinaut, Counter, stepRunning: true).Move);
        Assert.Equal(TalkMove.StopStep, t.Next(At(1.5 + 31 + 9), Antoinaut, Counter, stepRunning: true).Move);
    }

    [Fact]
    public void AfterAStepNearerItTriesOnceMore()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        var nearer = Counter + new Vector3(0, 0, 1.3f);
        Assert.Equal(TalkMove.Click, t.Next(At(3), Antoinaut, nearer, stepRunning: false).Move);
    }

    [Fact]
    public void AStepThatGetsNowhereTriesAnotherSideThenGivesUpWithTheReason()
    {
        // Already at the way's end: the ground reaches no nearer on this side (0.35.3 report: a node set in a cliff face, where the
        // run gave up after the first step went nowhere). Another side is tried before giving up.
        var t = new TalkTries();
        Refused(t, 0, Counter);
        var nearer = t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        Assert.Equal(TalkMove.Step, nearer.Move);
        Assert.False(nearer.OtherSide);
        var other = t.Next(At(3), Antoinaut, Counter, stepRunning: false);
        Assert.Equal(TalkMove.Step, other.Move);
        Assert.True(other.OtherSide);
        var d = t.Next(At(4.5), Antoinaut, Counter, stepRunning: false);
        Assert.Equal(TalkMove.GiveUp, d.Move);
        Assert.Contains("no ground nearer", d.Reason);
        Assert.Equal(d.Reason, t.GivenUp(Antoinaut, Counter, At(5)));
    }

    [Fact]
    public void AShortStepThatReachedItsSpotClicksAgainFromThere()
    {
        // Engerrand in Limsa Lominsa Lower Decks (14:08 report): the step to another side was 0.4 yalms and ended within its 0.3
        // of the spot, so the character moved under 0.3. It reached the spot that works and must click there, not give up.
        var t = new TalkTries();
        Refused(t, 0, Counter);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        var near = Counter + new Vector3(0, 0, 1.3f);
        Refused(t, 3, near);
        Assert.True(t.Next(At(4.5), Antoinaut, near, stepRunning: false).OtherSide);
        var spot = near + new Vector3(0.2f, 0, -0.1f);
        Assert.Equal(TalkMove.Click, t.Next(At(5), Antoinaut, spot, stepRunning: false, stepReachedSpot: true).Move);
    }

    [Fact]
    public void AStepToAnotherSideThatGetsThereClicksAgainFromThere()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        Assert.True(t.Next(At(3), Antoinaut, Counter, stepRunning: false).OtherSide);
        var round = Counter + new Vector3(2, 0, 1);
        Assert.Equal(TalkMove.Click, t.Next(At(5), Antoinaut, round, stepRunning: false).Move);
        // Refused there too: given up, every step spent.
        t.Clicked(At(5), Antoinaut, round);
        t.Seen(At(5.1), TalkTries.UnableFromHere);
        Assert.Equal(TalkMove.GiveUp, t.Next(At(6.5), Antoinaut, round, stepRunning: false).Move);
    }

    [Fact]
    public void TheStepsKnowEverySpotAClickWasRefusedFrom()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        var nearer = Counter + new Vector3(0, 0, 1.3f);
        Refused(t, 3, nearer);
        Assert.Equal(new[] { Counter, nearer }, t.RefusedFrom);
        // Another target starts with none.
        t.Next(At(5), 0x4000_9999, Counter, stepRunning: false);
        Assert.Empty(t.RefusedFrom);
    }

    [Fact]
    public void ARefusalOnTheMountDoesNotHoldOnceTheCharacterIsOffIt()
    {
        // 0.35.3 report: the click on the node went out from the mount and was refused; the run then got off the mount at the same
        // spot, but no click went out again from there (the refusal and the give-up held for the spot), and the node was given up.
        var t = new TalkTries();
        Assert.Equal(TalkMove.Click, t.Next(At(0), Antoinaut, Counter, stepRunning: false, mounted: true).Move);
        t.Clicked(At(0), Antoinaut, Counter, mounted: true);
        t.Seen(At(0.1), TalkTries.UnableFromHere);
        Assert.Equal(TalkMove.Step, t.Next(At(1.5), Antoinaut, Counter, stepRunning: false, mounted: true).Move);
        Assert.Equal(TalkMove.Step, t.Next(At(3), Antoinaut, Counter, stepRunning: false, mounted: true).Move);
        Assert.Equal(TalkMove.GiveUp, t.Next(At(4.5), Antoinaut, Counter, stepRunning: false, mounted: true).Move);
        // Off the mount, at the same spot: one more click, as from a new spot.
        Assert.Null(t.GivenUp(Antoinaut, Counter, At(5), mounted: false));
        Assert.Equal(TalkMove.Click, t.Next(At(5), Antoinaut, Counter, stepRunning: false, mounted: false).Move);
        // Refused off the mount too: the steps start again from there, and the give-up then holds.
        t.Clicked(At(5), Antoinaut, Counter, mounted: false);
        t.Seen(At(5.1), TalkTries.UnableFromHere);
        Assert.Equal(TalkMove.Step, t.Next(At(6.5), Antoinaut, Counter, stepRunning: false, mounted: false).Move);
    }

    [Fact]
    public void AGiveUpOnTheMountHoldsWhileTheCharacterIsStillOnIt()
    {
        // Still on the mount, every look gives up again: no click goes out a moment after the refused one, over and over.
        var t = new TalkTries();
        t.Clicked(At(0), Antoinaut, Counter, mounted: true);
        t.Seen(At(0.1), TalkTries.UnableFromHere);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false, mounted: true);
        t.Next(At(3), Antoinaut, Counter, stepRunning: false, mounted: true);
        Assert.Equal(TalkMove.GiveUp, t.Next(At(4.5), Antoinaut, Counter, stepRunning: false, mounted: true).Move);
        Assert.Equal(TalkMove.GiveUp, t.Next(At(4.6), Antoinaut, Counter, stepRunning: false, mounted: true).Move);
        Assert.Equal(TalkMove.GiveUp, t.Next(At(8), Antoinaut, Counter, stepRunning: false, mounted: true).Move);
        Assert.NotNull(t.GivenUp(Antoinaut, Counter, At(8), mounted: true));
    }

    [Fact]
    public void ARefusalOffTheMountStillHoldsWhileTheCharacterStaysOffIt()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.Equal(TalkMove.Step, t.Next(At(1.5), Antoinaut, Counter, stepRunning: false, mounted: false).Move);
    }

    [Fact]
    public void AStepTheNavigationRefusedTriesAnotherSideThenGivesUpWithTheNavigationsReason()
    {
        // On a roof beside the NPC, with no way down: the step nearer can't be walked, and the reason says why.
        const string why = "No way there: the character is on a roof or ledge 2 yalms beside it, not joined on foot to its ground, with no way down.";
        var t = new TalkTries();
        Refused(t, 0, Counter);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        Assert.True(t.Next(At(3), Antoinaut, Counter, stepRunning: false, stepFailure: why).OtherSide);
        var d = t.Next(At(4.5), Antoinaut, Counter, stepRunning: false, stepFailure: why);
        Assert.Equal(TalkMove.GiveUp, d.Move);
        Assert.Contains("roof or ledge", d.Reason);
        Assert.Contains("no way down", d.Reason);
    }

    [Fact]
    public void TwoStepsAtMostThenTheLastRefusalGivesUp()
    {
        var t = new TalkTries();
        var spot = Counter;
        for (var i = 0; i < TalkTries.MaxSteps; i++)
        {
            Refused(t, i * 3, spot);
            Assert.Equal(TalkMove.Step, t.Next(At(i * 3 + 1.5), Antoinaut, spot, stepRunning: false).Move);
            spot += new Vector3(0, 0, 0.5f);
        }
        Refused(t, 9, spot);
        // Given up as soon as the game says no the last time: the caller can say why before its own count runs out.
        Assert.NotNull(t.GivenUp(Antoinaut, spot, At(9.2)));
        Assert.Equal(TalkMove.GiveUp, t.Next(At(10.5), Antoinaut, spot, stepRunning: false).Move);
    }

    [Fact]
    public void GivingUpLastsUntilTheCharacterMovesOrAWhilePasses()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        t.Next(At(2), Antoinaut, Counter, stepRunning: false);
        t.Next(At(3), Antoinaut, Counter, stepRunning: false);
        Assert.NotNull(t.GivenUp(Antoinaut, Counter, At(4)));
        Assert.Null(t.GivenUp(0x4000_9999, Counter, At(4)));
        // The player walks round the counter: a fresh start from there.
        var moved = Counter + new Vector3(2, 0, 0);
        Assert.Null(t.GivenUp(Antoinaut, moved, At(4)));
        Assert.Equal(TalkMove.Click, t.Next(At(4), Antoinaut, moved, stepRunning: false).Move);
    }

    [Fact]
    public void GivingUpWearsOffAfterAWhile()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        t.Next(At(2), Antoinaut, Counter, stepRunning: false);
        t.Next(At(3), Antoinaut, Counter, stepRunning: false);
        var later = 3 + TalkTries.GiveUpFor.TotalSeconds + 1;
        Assert.Null(t.GivenUp(Antoinaut, Counter, At(later)));
        Assert.Equal(TalkMove.Click, t.Next(At(later), Antoinaut, Counter, stepRunning: false).Move);
    }

    [Fact]
    public void AnotherTargetStartsAfresh()
    {
        var t = new TalkTries();
        Refused(t, 0, Counter);
        Assert.Equal(TalkMove.Click, t.Next(At(1.5), 0x4000_9999, Counter, stepRunning: false).Move);
    }
}
