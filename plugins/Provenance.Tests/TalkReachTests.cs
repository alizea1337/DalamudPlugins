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
            false, "", null), driver.Trip!.InitialPlanWindow, 32));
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
    public void AStepThatGetsNowhereGivesUpWithTheReason()
    {
        // Already at the way's end: the ground reaches no nearer.
        var t = new TalkTries();
        Refused(t, 0, Counter);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        var d = t.Next(At(3), Antoinaut, Counter, stepRunning: false);
        Assert.Equal(TalkMove.GiveUp, d.Move);
        Assert.Contains("no ground nearer", d.Reason);
        Assert.Equal(d.Reason, t.GivenUp(Antoinaut, Counter, At(3.5)));
    }

    [Fact]
    public void AStepTheNavigationRefusedGivesUpWithTheNavigationsReason()
    {
        // On a roof beside the NPC, with no way down: the step nearer can't be walked, and the reason says why.
        var t = new TalkTries();
        Refused(t, 0, Counter);
        t.Next(At(1.5), Antoinaut, Counter, stepRunning: false);
        var d = t.Next(At(3), Antoinaut, Counter, stepRunning: false,
            stepFailure: "No way there: the character is on a roof or ledge 2 yalms beside it, not joined on foot to its ground, with no way down.");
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
