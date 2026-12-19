using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public sealed class GatheringSpotTests
{
    private static readonly Vector3 QitariCamp = new(787, -45.9f, -218.6f);
    private static readonly GatheringSpot[] EggSpots =
    [
        new(33003, new(263.7f, -15.7f, 659.7f)),
        new(33004, new(235.4f, -17.5f, 645.3f)),
        new(33005, new(214.8f, -19.6f, 623.7f)),
        new(0, new(237.956f, QitariCamp.Y, 642.877f), 689),
    ];

    [Fact]
    public void From_the_Qitari_camp_each_known_egg_spawn_is_tried_before_scouting_the_quest_marker()
    {
        var search = new GatheringSpotSearch();

        foreach (var point in new uint[] { 33005, 33003, 33004, 0 })
        {
            var next = search.Remaining(EggSpots, QitariCamp).First();
            Assert.Equal(point, next.Point);
            search.Mark(next);
        }

        Assert.Empty(search.Remaining(EggSpots, QitariCamp));
    }

    [Fact]
    public void Searching_an_area_with_only_a_map_marker_can_finish_the_round()
    {
        GatheringSpot[] markerOnly = [EggSpots[^1]];
        var search = new GatheringSpotSearch();

        search.Mark(search.Remaining(markerOnly, QitariCamp).Single());
        Assert.Empty(search.Remaining(markerOnly, QitariCamp));

        search.Restart(markerOnly);
        Assert.Single(search.Remaining(markerOnly, QitariCamp));
    }

    [Fact]
    public void Separate_gathering_areas_can_use_the_same_unmapped_coordinates()
    {
        var first = EggSpots[^1];
        var second = new GatheringSpot(0, first.At, 690);
        var search = new GatheringSpotSearch();

        search.Mark(first);

        Assert.Equal(second, Assert.Single(search.Remaining([first, second], QitariCamp)));
    }

    [Fact]
    public void Known_spawns_keep_the_standing_height_and_a_map_marker_lets_travel_find_the_floor()
    {
        var stand = new Vector3(215.3f, -19.1f, 624.0f);
        Assert.Equal(stand.Y, EggSpots[2].ApproachHeight(stand));
        Assert.Equal(0f, EggSpots[2].ApproachHeight(Vector3.Zero));
        Assert.Null(EggSpots[^1].ApproachHeight(stand));
    }
    // 0.36.2 report: Birch Log is linked to one spawn point of its node group in The Sea of Clouds (point 31400). When that
    // point wasn't up, the gatherer arrived, found no node, started the round again and was sent to the same spot,
    // where it was already standing: 1,246 trips in a few minutes until the player moved.
    private const uint BirchLog = 12579, BirchBranch = 12580, BirchGroup = 356;
    private static readonly GatheringSpot[] BirchSpot = [new(31400, new(310.0f, -117.3f, 530.7f))];

    /// <summary>The gatherer's own loop over a node's spots, none of which has the node: how many looks, and why it gave up.</summary>
    private static (int Looks, SpotRound Why) LooksBeforeGivingUp(GatheringSpotSearch search, uint item, uint group, GatheringSpot[] spots, Vector3 from,
        bool arrives = true)
    {
        var looks = 0;
        var why = SpotRound.Again;
        while (looks < 100)
        {
            if (search.Remaining(spots, from).Count == 0 && (why = search.StartAnotherRound(item, group, spots)) != SpotRound.Again) break;
            search.Mark(search.Remaining(spots, from)[0], arrives);
            looks++;
        }
        return (looks, why);
    }

    [Fact]
    public void A_node_whose_only_known_spot_stays_empty_is_looked_at_twice_then_given_up()
    {
        var search = new GatheringSpotSearch();

        Assert.Equal((GatheringSpotSearch.RoundsWithoutNode, SpotRound.NoNodeFound), LooksBeforeGivingUp(search, BirchLog, BirchGroup, BirchSpot, BirchSpot[0].At));
    }

    [Fact]
    public void Every_spot_of_a_node_is_looked_at_twice_before_it_is_given_up()
    {
        GatheringSpot[] spots = [new(31402, new(100.7f, -146.3f, 502.2f)), new(31403, new(159.3f, -147.0f, 455.2f)), new(31404, new(78.9f, -145.5f, 580.7f))];
        var search = new GatheringSpotSearch();

        Assert.Equal(6, LooksBeforeGivingUp(search, BirchBranch, BirchGroup, spots, spots[0].At).Looks);
    }

    [Fact]
    public void Spots_no_trip_got_to_give_up_as_out_of_reach_not_as_empty()
    {
        var search = new GatheringSpotSearch();

        Assert.Equal((2, SpotRound.NoneReached), LooksBeforeGivingUp(search, BirchLog, BirchGroup, BirchSpot, BirchSpot[0].At, arrives: false));
    }

    [Fact]
    public void Only_the_last_rounds_arrivals_count_a_spot_reached_before_them_doesnt_make_failed_trips_read_as_empty()
    {
        GatheringSpot[] spots = [BirchSpot[0], new(31401, new(322.0f, -124.2f, 593.2f))];
        var search = new GatheringSpotSearch();
        // The node just gathered at the first spot: marked as reached when it closed.
        search.Mark(spots[0]);

        // Then every trip fails, round after round.
        Assert.Equal(SpotRound.NoneReached, LooksBeforeGivingUp(search, BirchLog, BirchGroup, spots, spots[1].At, arrives: false).Why);
    }

    [Fact]
    public void A_node_tried_again_later_gets_its_looks_again_and_a_node_found_starts_the_count_over()
    {
        var search = new GatheringSpotSearch();
        LooksBeforeGivingUp(search, BirchLog, BirchGroup, BirchSpot, BirchSpot[0].At);

        // After the give-up's wait: the spot is looked at as on the first try.
        Assert.Equal(2, LooksBeforeGivingUp(search, BirchLog, BirchGroup, BirchSpot, BirchSpot[0].At).Looks);

        // One empty round, then the node was found and opened: the next empty rounds count from nothing.
        search.Mark(search.Remaining(BirchSpot, BirchSpot[0].At)[0]);
        Assert.Equal(SpotRound.Again, search.StartAnotherRound(BirchLog, BirchGroup, BirchSpot));
        search.NodeFound(BirchLog, BirchGroup);
        search.Mark(search.Remaining(BirchSpot, BirchSpot[0].At)[0]);
        Assert.Equal(SpotRound.Again, search.StartAnotherRound(BirchLog, BirchGroup, BirchSpot));
    }

    [Fact]
    public void Empty_rounds_count_per_item_and_node_group()
    {
        GatheringSpot[] other = [new(31406, new(-501.2f, 118.0f, -443.4f))];
        var search = new GatheringSpotSearch();
        search.Mark(BirchSpot[0]);
        Assert.Equal(SpotRound.Again, search.StartAnotherRound(BirchLog, BirchGroup, BirchSpot));

        // Another group, and another item of the same group (its spots are other points of the group): a count of their own.
        Assert.Equal(2, LooksBeforeGivingUp(search, BirchLog, 357, other, other[0].At).Looks);
        Assert.Equal(2, LooksBeforeGivingUp(search, BirchBranch, BirchGroup, other, other[0].At).Looks);
    }

    private static readonly GatheringSpot[] TwoPoints =
    [
        new(31401, new(300f, -120f, 600f)), new(31401, new(305f, -120f, 604f)), new(31401, new(310f, -120f, 608f)),
        new(31402, new(400f, -110f, 500f)),
    ];

    [Fact]
    public void Three_failed_trips_in_a_row_over_two_points_give_the_group_up_for_the_run()
    {
        var search = new GatheringSpotSearch();

        Assert.False(search.TripFailed(1, 7, TwoPoints[0], TwoPoints));
        Assert.False(search.TripFailed(1, 7, TwoPoints[1], TwoPoints));
        Assert.True(search.TripFailed(1, 7, TwoPoints[3], TwoPoints));
    }

    [Fact]
    public void Failed_trips_to_one_point_alone_dont_give_up_a_group_that_has_others()
    {
        // Nearest first visits a point's three positions in a row: the way to that one point may be what fails.
        var search = new GatheringSpotSearch();

        foreach (var spot in TwoPoints[..3]) Assert.False(search.TripFailed(1, 7, spot, TwoPoints));
        Assert.True(search.TripFailed(1, 7, TwoPoints[3], TwoPoints));
    }

    [Fact]
    public void An_arrival_breaks_the_run_of_failed_trips()
    {
        var search = new GatheringSpotSearch();
        search.TripFailed(1, 7, TwoPoints[0], TwoPoints);
        search.TripFailed(1, 7, TwoPoints[3], TwoPoints);

        search.TripArrived(1, 7);

        Assert.False(search.TripFailed(1, 7, TwoPoints[0], TwoPoints));
        Assert.False(search.TripFailed(1, 7, TwoPoints[3], TwoPoints));
        Assert.True(search.TripFailed(1, 7, TwoPoints[1], TwoPoints));
    }

    [Fact]
    public void A_group_with_one_point_gives_up_after_three_failed_trips_to_it()
    {
        var search = new GatheringSpotSearch();

        Assert.False(search.TripFailed(1, 7, TwoPoints[0], TwoPoints[..3]));
        Assert.False(search.TripFailed(1, 7, TwoPoints[1], TwoPoints[..3]));
        Assert.True(search.TripFailed(1, 7, TwoPoints[2], TwoPoints[..3]));
    }

    [Fact]
    public void Failed_trips_count_per_item_and_group()
    {
        var search = new GatheringSpotSearch();
        search.TripFailed(1, 7, TwoPoints[0], TwoPoints);
        search.TripFailed(1, 7, TwoPoints[3], TwoPoints);

        Assert.False(search.TripFailed(2, 7, TwoPoints[1], TwoPoints));
    }
}
