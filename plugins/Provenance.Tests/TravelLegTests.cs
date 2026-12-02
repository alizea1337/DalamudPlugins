using System.Numerics;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class TravelLegTests
{
    [Fact]
    public void ASappyEndingKeepsTheGroundChosenBeforeTakeoffOnlyForThatRequest()
    {
        var ledge = new Vector3(-56, 8, 32);
        var lowerFloor = new Vector3(-61, 0, 36);
        var leg = new TravelLeg(1, ledge);
        Assert.Equal(ledge, leg.GroundFor(1) ?? lowerFloor);
        Assert.Null(leg.GroundFor(null));
        Assert.Null(leg.GroundFor(2));
    }

    [Fact]
    public void ATargetInViewOrASeparateLandingLegHasNoFixedFloor()
    {
        Assert.Null(new TravelLeg(1, null).GroundFor(1));
        Assert.Null(new TravelLeg(null, Vector3.Zero).GroundFor(null));
    }

    [Theory]
    [InlineData(true, false, true, true)] // Bo Zu, on foot with flight unlocked
    [InlineData(false, false, true, false)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, false)]
    public void ARouteCanIncludeTakeoffIfTheNavigatorCanMountOrThePlayerIsMounted(
        bool navigatorCanMount, bool mounted, bool flightUnlocked, bool expected)
        => Assert.Equal(expected, TravelLeg.MayTakeOff(navigatorCanMount, mounted, flightUnlocked));
}
