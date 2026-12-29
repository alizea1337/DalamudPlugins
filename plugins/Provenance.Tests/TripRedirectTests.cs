using System.Numerics;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Whether a new goal can be handed to the trip under way (a quest's target coming into view on the way to its marker), so the
/// character keeps moving while the way there is worked out, instead of the trip being stopped and started again.
/// </summary>
public class TripRedirectTests
{
    private static readonly RedirectCheck Moving = new(Here: 154, TripZone: 154, NewZone: 154, OrdinaryLeg: true, PortalAhead: false,
        Giver: false, ModeChanged: false, Walking: true, OwnManoeuvre: false, TransportEvent: false, NavMoving: true);

    [Fact]
    public void ATripWalkingOrFlyingInTheSameZoneTakesTheNewGoal() => Assert.Null(TripRedirect.WhyNot(Moving));

    [Fact]
    public void AnotherZoneStartsAgain()
    {
        Assert.NotNull(TripRedirect.WhyNot(Moving with { NewZone = 155 }));
        Assert.NotNull(TripRedirect.WhyNot(Moving with { TripZone = 155 }));
    }

    [Fact]
    public void APortalOrAGiversLandingStartsAgain()
    {
        Assert.NotNull(TripRedirect.WhyNot(Moving with { OrdinaryLeg = false }));
        Assert.NotNull(TripRedirect.WhyNot(Moving with { PortalAhead = true }));
        Assert.NotNull(TripRedirect.WhyNot(Moving with { Giver = true }));
    }

    [Fact]
    public void AnotherWayOfTravellingStartsAgain() => Assert.NotNull(TripRedirect.WhyNot(Moving with { ModeChanged = true }));

    [Fact]
    public void ATeleportACrystalOrABorderUnderWayStartsAgain() => Assert.NotNull(TripRedirect.WhyNot(Moving with { Walking = false }));

    [Fact]
    public void TravelsOwnManoeuvreOrATransportStartsAgain()
    {
        Assert.NotNull(TripRedirect.WhyNot(Moving with { OwnManoeuvre = true }));
        Assert.NotNull(TripRedirect.WhyNot(Moving with { TransportEvent = true }));
    }

    [Fact]
    public void ANavigationTripThatIsntWalkingOrCruisingStartsAgain() => Assert.NotNull(TripRedirect.WhyNot(Moving with { NavMoving = false }));

    [Fact]
    public void AMountInTheAirFliesOnToTheNextGatheringSpot() => Assert.Null(TripRedirect.WhyNotNextSpot(Moving, inFlight: true, away: 120, sameEnd: true));

    [Fact]
    public void OnTheGroundTheTripToTheNextGatheringSpotStartsAgain()
        => Assert.NotNull(TripRedirect.WhyNotNextSpot(Moving, inFlight: false, away: 120, sameEnd: true));

    [Fact]
    public void AGatheringSpotATeleportCouldBeQuickerToStartsAgain()
        => Assert.NotNull(TripRedirect.WhyNotNextSpot(Moving, inFlight: true, away: 500, sameEnd: true));

    [Fact]
    public void AGatheringSpotStoodAtOtherwiseStartsAgain()
        => Assert.NotNull(TripRedirect.WhyNotNextSpot(Moving, inFlight: true, away: 120, sameEnd: false));

    [Fact]
    public void AFlightComingDownStartsAgainForTheNextGatheringSpotToo()
        => Assert.NotNull(TripRedirect.WhyNotNextSpot(Moving with { NavMoving = false }, inFlight: true, away: 120, sameEnd: true));

    [Theory]
    [InlineData(5, false)]
    [InlineData(40, true)]
    public void OnlyATargetSeenFarFromWhereTheTripGoesIsAnotherGoal(float off, bool other)
        => Assert.Equal(other, TripRedirect.AnotherGoal(new Vector3(100, 10, 0), new Vector3(100 + off, 10, 0)));
}
