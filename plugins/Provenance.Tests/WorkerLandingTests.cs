using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class WorkerLandingTests
{
    [Fact]
    public void ARefusedLandingAsksForOneRouteToTheStandAndStopsIfStillAirborne()
    {
        var landing = new WorkerLanding();
        Assert.Equal(LandingStep.Press, landing.Next(inFlight: true));
        Assert.Equal(LandingStep.Press, landing.Next(inFlight: true));
        Assert.False(landing.WaitForRoute(true));
        Assert.Equal(LandingStep.RouteToStand, landing.Next(inFlight: true));
        Assert.True(landing.WaitForRoute(true));
        Assert.False(landing.WaitForRoute(false));
        Assert.Equal(LandingStep.Fail, landing.Next(inFlight: true));
    }

    [Fact]
    public void AnAirborneArrivalMayTryOneJoinedAlternativeUnlessStopped()
    {
        var landing = new WorkerLanding();
        Assert.Equal(LandingStep.RouteToStand, landing.Next(true, high: true));
        Assert.False(landing.CanTryFloor(true, new NavFailure("stop", ByPlayer: true)));
        Assert.False(landing.CanTryFloor(true, new NavFailure("steering", SteeringRequest: 1)));
        Assert.False(landing.CanTryFloor(true, new NavFailure("input fault")));
        Assert.False(landing.CanTryFloor(true, new NavFailure("wait", Retryable: true)));
        Assert.True(landing.CanTryFloor(true, new NavFailure("air", LandingRefused: true)));
        Assert.True(landing.CanTryFloor(true, new NavFailure("no route", MapAnswer: true)));
        Assert.False(landing.CanTryFloor(inFlight: false, failure: null));
        Assert.True(landing.CanTryFloor(inFlight: true, failure: null));
        Assert.Equal(LandingStep.RouteToFloor, landing.Next(true, floorAvailable: true));
        Assert.True(landing.WaitForRoute(true));
        Assert.False(landing.CanTryFloor(inFlight: true, failure: null));
        Assert.Equal(LandingStep.Fail, landing.Next(true, floorAvailable: true));
    }

    [Fact]
    public void AboveACliffTheStandComesFirstAndGroundDismountsStayBounded()
    {
        var landing = new WorkerLanding();
        Assert.Equal(LandingStep.RouteToStand, landing.Next(inFlight: true, high: true));
        for (var i = 0; i < 8; i++) Assert.Equal(LandingStep.Press, landing.Next(inFlight: false));
        Assert.Equal(LandingStep.Fail, landing.Next(inFlight: false));
    }

    [Fact]
    public void ACordialNeverMovesTheCharacterAwayFromAnOpenableNode()
    {
        var landing = new WorkerLanding();
        Assert.Equal(LandingStep.Press, landing.Next(inFlight: true, forCordial: true));
        Assert.Equal(LandingStep.Press, landing.Next(inFlight: true, forCordial: true));
        Assert.Equal(LandingStep.Fail, landing.Next(inFlight: true, forCordial: true));
    }
}
