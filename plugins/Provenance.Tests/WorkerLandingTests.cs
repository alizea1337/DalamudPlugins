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
