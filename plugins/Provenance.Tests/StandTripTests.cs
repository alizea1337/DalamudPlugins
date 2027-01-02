using Provenance.Core.Logic.Fishing;
using Xunit;

namespace Provenance.Tests;

/// <summary>How the fisher travels to a place to stand when one trip serves several fish.</summary>
public class StandTripTests
{
    [Theory]
    [InlineData(true, true, false, true)]   // several fish, the hole is in this zone: straight there, no fare
    [InlineData(true, true, true, false)]   // the straight way failed once: everything is allowed
    [InlineData(true, false, false, false)] // another zone: an ordinary trip
    [InlineData(false, true, false, false)] // one fish alone: an ordinary trip
    public void Only_the_first_shared_trip_inside_a_zone_goes_straight(bool shared, bool sameZone, bool failedBefore, bool straight)
        => Assert.Equal(straight, StandTrips.Straight(shared, sameZone, failedBefore));

    [Theory]
    [InlineData(true, true, true)]    // cut off on the ground: the same place again with teleports and fares
    [InlineData(true, false, false)]  // no longer in the zone: another stand there won't help either
    [InlineData(false, true, false)]  // the ordinary trip failed as well: now the place counts as failed
    [InlineData(false, false, false)]
    public void A_straight_trip_that_fails_is_tried_once_more_without_limits(bool straight, bool sameZone, bool again)
        => Assert.Equal(again, StandTrips.TryOrdinary(straight, sameZone));

    [Fact]
    public void A_place_counts_as_failed_only_after_the_ordinary_trip_to_it()
    {
        var failedBefore = false;
        var trips = 0;
        bool straight;
        do
        {
            straight = StandTrips.Straight(shared: true, sameZone: true, failedBefore);
            trips++;
            failedBefore = true;
        }
        while (StandTrips.TryOrdinary(straight, sameZone: true));

        Assert.Equal(2, trips);
        Assert.False(straight);
    }

    [Theory]
    [InlineData(true, false, true, true)]    // at the stand, but the zone changed
    [InlineData(true, false, false, false)]  // still travelling (the trip judges it), choosing, buying bait or fishing
    [InlineData(true, true, true, false)]    // still in the zone
    [InlineData(false, false, true, false)]  // one fish alone keeps its own handling
    public void A_zone_change_at_the_stand_makes_a_shared_trip_choose_again(bool shared, bool sameZone, bool atStand, bool again)
        => Assert.Equal(again, StandTrips.ChooseAgain(shared, sameZone, atStand));
}
