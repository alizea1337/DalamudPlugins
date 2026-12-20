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
}
