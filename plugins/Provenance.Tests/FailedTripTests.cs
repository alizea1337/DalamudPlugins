using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>A failed trip to an NPC of the shipped table, once more without the height the table gave.</summary>
public sealed class FailedTripTests
{
    private static readonly FailedTrip NoWayAtItsHeight = new(HeightGiven: true, SpotOutOfReach: true);

    [Fact]
    public void A_spot_not_reached_at_its_height_is_tried_without_it()
        => Assert.True(NoWayAtItsHeight.AgainWithoutHeight);

    [Fact]
    public void The_trip_without_a_height_is_the_last()
        => Assert.False((NoWayAtItsHeight with { HeightGiven = false }).AgainWithoutHeight);

    [Fact]
    public void A_failure_that_says_nothing_about_the_height_gets_no_second_trip()
    {
        // A teleport that failed, a timeout.
        Assert.False((NoWayAtItsHeight with { SpotOutOfReach = false }).AgainWithoutHeight);
        // A plan that timed out: the same trip may pass.
        Assert.False((NoWayAtItsHeight with { Passing = true }).AgainWithoutHeight);
        // The trip went for the NPC itself, not for the table's spot.
        Assert.False((NoWayAtItsHeight with { TargetSeen = true }).AgainWithoutHeight);
    }

    [Fact]
    public void A_trip_somebody_ended_is_not_started_again()
        => Assert.False((NoWayAtItsHeight with { Ended = true }).AgainWithoutHeight);
}
