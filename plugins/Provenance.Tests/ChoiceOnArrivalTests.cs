using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A node's spot picked from another zone is only the first in the data's order: where the character comes out isn't known yet. On
/// arrival it is picked again, once, before the first step.
/// </summary>
public class ChoiceOnArrivalTests
{
    [Fact]
    public void ATripFromAnotherZoneChoosesAgainOnceTheCharacterStandsInTheNodesZone()
    {
        var choice = new ChoiceOnArrival();
        choice.TripBegan(fromAnotherZone: true, ownOrder: false);
        Assert.False(choice.Due(inNodesZone: false, beforeFirstStep: false)); // casting, loading
        Assert.False(choice.Due(inNodesZone: true, beforeFirstStep: false)); // the map isn't ready yet
        Assert.True(choice.Due(inNodesZone: true, beforeFirstStep: true));
        Assert.True(choice.FromArrival);
        // Once: the trip it leads to starts here, and is not chosen again.
        Assert.False(choice.Due(inNodesZone: true, beforeFirstStep: true));
        choice.TripBegan(fromAnotherZone: false, ownOrder: false);
        Assert.False(choice.Due(inNodesZone: true, beforeFirstStep: true));
        Assert.False(choice.FromArrival);
    }

    [Theory]
    [InlineData(false, false)] // the character was in the zone already: chosen from where it stands
    [InlineData(true, true)] // a timed sweep, a quest's area, a spot with a fixed stand
    public void OtherTripsKeepTheSpotTheyWereSentTo(bool fromAnotherZone, bool ownOrder)
    {
        var choice = new ChoiceOnArrival();
        choice.TripBegan(fromAnotherZone, ownOrder);
        Assert.False(choice.Due(inNodesZone: true, beforeFirstStep: true));
    }

    [Fact]
    public void ATripThatHasSetOffIsNotTurnedRound()
    {
        var choice = new ChoiceOnArrival();
        choice.TripBegan(fromAnotherZone: true, ownOrder: false);
        choice.SetOff();
        // Back at an aetheryte later (a teleport within the zone after getting stuck).
        Assert.False(choice.Due(inNodesZone: true, beforeFirstStep: true));
    }

    [Fact]
    public void ANewChoiceForgetsTheArrival()
    {
        var choice = new ChoiceOnArrival();
        choice.TripBegan(fromAnotherZone: true, ownOrder: false);
        Assert.True(choice.Due(inNodesZone: true, beforeFirstStep: true));
        choice.Clear();
        Assert.False(choice.FromArrival);
    }

    [Fact]
    public void OnArrivalTheNearestSpotComesFirstWhereTheDatasOrderDidBefore()
    {
        var far = new GatheringSpot(1, new Vector3(562, 0, 0));
        var near = new GatheringSpot(2, new Vector3(0, 0, 445));
        var search = new GatheringSpotSearch();
        Assert.Equal(far, search.Remaining([far, near], from: null)[0]);
        Assert.Equal(near, search.Remaining([far, near], from: Vector3.Zero)[0]);
        // One looked at already isn't gone back to for being nearest.
        search.Mark(near);
        Assert.Equal(far, search.Remaining([far, near], from: Vector3.Zero)[0]);
    }

    [Fact]
    public void AfterChoosingAgainAMapAnswerNeverOffersTheAetheryteTheCharacterCameOutAt()
    {
        var arrival = new TeleportArrival();
        arrival.NewTrip(fromArrival: false);
        arrival.Asked(7);
        Assert.True(arrival.MayRescueTo(7)); // not there yet
        arrival.Arrived();
        Assert.False(arrival.MayRescueTo(7));

        arrival.NewTrip(fromArrival: true);
        Assert.False(arrival.MayRescueTo(7));
        Assert.True(arrival.MayRescueTo(8));

        // Any other trip begins afresh.
        arrival.NewTrip(fromArrival: false);
        Assert.True(arrival.MayRescueTo(7));
    }
}
