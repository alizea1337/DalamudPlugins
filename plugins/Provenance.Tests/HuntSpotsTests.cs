using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Combat;
using Xunit;

namespace Provenance.Tests;

public sealed class HuntSpotsTests
{
    [Fact]
    public void TheOtherAreasLeftLeaveOutThoseWithNoWayAndEndWithTheLastRound()
    {
        var spots = new HuntSpots(3, rounds: 2);
        Assert.Equal(2, spots.OthersLeft);
        spots.TravelFailed(false);
        Assert.Equal(1, spots.OthersLeft); // the first one, due again in the second round, has no way to it
        var once = new HuntSpots(3, rounds: 1);
        once.NotFound();
        once.NotFound();
        Assert.Equal(0, once.OthersLeft);
    }

    /// <summary>Where the hunt goes, trip by trip, until it gives up, when every trip fails (as the 0.36.2 report's Mists biast).</summary>
    private static List<(int Spot, bool FromAbove)> TripsWhenNoneArrives(HuntSpots spots, bool groundAboveDiffers = true)
    {
        var trips = new List<(int, bool)>();
        while (trips.Count < 50)
        {
            trips.Add((spots.Spot, spots.FromAbove));
            if (!spots.TravelFailed(groundAboveDiffers)) break;
        }
        return trips;
    }

    [Fact]
    public void HuntTripsSkipCoolingSpotsAndOnlyTheFirstApproachCanTakeAShortcut()
    {
        var order = new HuntSpots(3);
        var first = order.NextTrip(i => i == 0);
        Assert.Equal(1, first!.Value.Spot);
        Assert.True(first.Value.AllowShortcut);
        Assert.True(order.TravelFailed(true));
        var retry = order.NextTrip(i => i == 0);
        Assert.Equal(1, retry!.Value.Spot);
        Assert.False(retry.Value.AllowShortcut);
        Assert.Null(new HuntSpots(3).NextTrip(_ => true));
    }

    [Fact]
    public void Restarting_a_hunt_skips_the_failed_destination_until_its_cooldown_expires()
    {
        var failures = new HuntRouteFailures();
        var now = DateTime.UnixEpoch;
        var centre = new System.Numerics.Vector2(10, 20);
        failures.Record(400, centre, now);

        Assert.True(failures.Avoid(400, centre, now.AddMinutes(1)));
        Assert.False(failures.Avoid(401, centre, now));
        Assert.False(failures.Avoid(400, centre + System.Numerics.Vector2.One, now));
        Assert.False(failures.Avoid(400, centre, now.AddMinutes(5)));
    }

    [Fact]
    public void A_spot_the_trip_cant_reach_at_the_players_height_is_tried_once_on_the_ground_above_then_left_for_good()
    {
        // 0.36.2 report: four Mists biast areas in The Churning Mists, each aimed at the floor nearest the character's height
        // (a ledge under the islands); each failed, and the hunt went round all four three times before it gave up.
        var trips = TripsWhenNoneArrives(new HuntSpots(4));

        Assert.Equal(new List<(int, bool)> { (0, false), (0, true), (1, false), (1, true), (2, false), (2, true), (3, false), (3, true) }, trips);
    }

    [Fact]
    public void One_unreachable_area_does_not_restart_the_whole_search_after_its_alternate_floor_fails()
    {
        var trips = TripsWhenNoneArrives(new HuntSpots(1));

        Assert.Equal(new List<(int, bool)> { (0, false), (0, true) }, trips);
    }

    [Fact]
    public void Giving_up_says_whether_no_area_was_reached_or_the_monster_wasnt_found()
    {
        var unreachable = new HuntSpots(2);
        TripsWhenNoneArrives(unreachable);
        Assert.True(unreachable.NoneReached);

        var searched = new HuntSpots(2);
        Assert.True(searched.TravelFailed(false));
        while (searched.NotFound()) { }
        Assert.False(searched.NoneReached);
    }

    [Fact]
    public void Without_other_ground_above_a_spot_that_cant_be_reached_is_left_at_once()
    {
        var trips = TripsWhenNoneArrives(new HuntSpots(3), groundAboveDiffers: false);

        Assert.Equal(new List<(int, bool)> { (0, false), (1, false), (2, false) }, trips);
    }

    [Fact]
    public void A_spot_reached_from_above_is_gone_to_from_above_in_later_rounds_and_a_lost_spot_is_skipped()
    {
        var spots = new HuntSpots(3);
        Assert.True(spots.TravelFailed(true));   // spot 0 at the character's height
        Assert.True(spots.NotFound());           // spot 0 from above: arrived, no monster
        Assert.True(spots.TravelFailed(false));  // spot 1: can't be reached, nothing above
        Assert.Equal((2, false), (spots.Spot, spots.FromAbove));
        Assert.True(spots.NotFound());           // spot 2: arrived, no monster

        // The next round: spot 0 from above straight away, spot 1 left out.
        Assert.Equal((0, true), (spots.Spot, spots.FromAbove));
        Assert.True(spots.NotFound());
        Assert.Equal((2, false), (spots.Spot, spots.FromAbove));
    }

    [Fact]
    public void Spots_reached_without_a_monster_are_searched_three_rounds_before_the_hunt_gives_up()
    {
        var spots = new HuntSpots(2);
        var searches = 1;
        while (spots.NotFound()) searches++;

        Assert.Equal(6, searches);
    }

    [Fact]
    public void After_a_sweep_there_is_one_local_respawn_wait_with_a_fixed_deadline()
    {
        var start = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var spots = new HuntSpots(2);
        Assert.False(spots.WaitForRespawn(start));
        Assert.True(spots.NotFound());

        Assert.True(spots.WaitForRespawn(start));
        Assert.True(spots.WaitForRespawn(start + HuntSpots.RespawnSearch - TimeSpan.FromSeconds(1)));
        Assert.False(spots.WaitForRespawn(start + HuntSpots.RespawnSearch));

        Assert.True(spots.NotFound());
        Assert.True(spots.NotFound());
        Assert.False(spots.WaitForRespawn(start.AddMinutes(5)));
    }

    [Fact]
    public void A_long_order_goes_on_past_the_three_rounds_while_the_areas_still_give_the_drop()
    {
        var spots = new HuntSpots(4);
        spots.Counted(20); // what the bags held at the start
        var held = 20;
        for (var visit = 0; visit < 40; visit++)
        {
            Assert.Equal(visit % 4, spots.Spot);
            spots.Counted(++held);
            Assert.True(spots.NotFound());
        }

        // The drops stop. The last one came in at the fourth area of a first round: the two other rounds, then the hunt gives up.
        var searches = 1;
        while (spots.NotFound()) searches++;
        Assert.Equal(8, searches);
    }

    [Fact]
    public void A_drop_from_the_only_area_allows_another_respawn_wait()
    {
        var start = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var spots = new HuntSpots(1);
        spots.Counted(0);
        Assert.True(spots.WaitForRespawn(start));
        Assert.False(spots.WaitForRespawn(start + HuntSpots.RespawnSearch));

        spots.Counted(1);
        Assert.True(spots.WaitForRespawn(start.AddMinutes(5)));
        Assert.False(spots.WaitForRespawn(start.AddMinutes(5) + HuntSpots.RespawnSearch));
    }

    [Fact]
    public void Bags_that_read_as_empty_for_a_moment_or_an_unchanged_count_renew_nothing()
    {
        var spots = new HuntSpots(2);
        spots.Counted(5);
        var searches = 1;
        while (spots.NotFound())
        {
            searches++;
            spots.Counted(0);
            spots.Counted(5);
        }
        Assert.Equal(6, searches);
    }

    [Fact]
    public void A_drop_leaves_an_area_no_trip_reached_out()
    {
        var spots = new HuntSpots(2);
        spots.Counted(0);
        Assert.True(spots.TravelFailed(false));
        spots.Counted(1);
        Assert.Equal(1, spots.Spot);
        Assert.True(spots.NotFound());
        Assert.Equal(1, spots.Spot);
    }

    [Fact]
    public void With_one_round_each_area_is_searched_once_and_once_more_after_each_drop_ending_where_that_came_in()
    {
        var start = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var spots = new HuntSpots(3, rounds: 1);
        spots.Counted(0);
        Assert.True(spots.NotFound());
        Assert.True(spots.NotFound());
        spots.Counted(1); // at the last area

        Assert.True(spots.WaitForRespawn(start));
        Assert.True(spots.NotFound());
        Assert.Equal(0, spots.Spot);
        Assert.False(spots.WaitForRespawn(start.AddMinutes(2)));
        Assert.True(spots.NotFound());
        Assert.Equal(1, spots.Spot);
        Assert.True(spots.NotFound());
        Assert.Equal(2, spots.Spot);
        Assert.False(spots.NotFound());
    }

    [Fact]
    public void With_one_round_the_area_that_gave_the_drop_is_searched_again_after_the_others()
    {
        var spots = new HuntSpots(2, rounds: 1);
        spots.Counted(0);
        spots.Counted(1); // at the first area
        Assert.True(spots.NotFound());
        Assert.Equal(1, spots.Spot);
        Assert.True(spots.NotFound());
        Assert.Equal(0, spots.Spot);
        Assert.False(spots.NotFound());
    }

    [Fact]
    public void When_the_last_area_has_no_way_to_it_the_respawn_wait_is_taken_back_at_the_area_that_gave_the_drop()
    {
        var start = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var spots = new HuntSpots(3, rounds: 1);
        spots.Counted(0);
        spots.Counted(1); // at the first area
        Assert.True(spots.NotFound());
        Assert.True(spots.NotFound());
        Assert.True(spots.TravelFailed(false));

        Assert.Equal(0, spots.Spot);
        Assert.True(spots.WaitForRespawn(start));
        Assert.False(spots.WaitForRespawn(start + HuntSpots.RespawnSearch));
        Assert.False(spots.NotFound());
    }

    [Fact]
    public void When_the_last_areas_of_the_only_round_have_no_way_to_them_the_respawn_wait_is_taken_at_one_that_has()
    {
        var start = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var spots = new HuntSpots(4, rounds: 1);
        for (var spot = 0; spot < 2; spot++)
        {
            Assert.False(spots.WaitForRespawn(start));
            Assert.True(spots.NotFound());
        }
        Assert.True(spots.TravelFailed(false));
        Assert.True(spots.TravelFailed(false));

        Assert.Equal(0, spots.Spot);
        Assert.True(spots.WaitForRespawn(start.AddMinutes(1)));
        Assert.False(spots.WaitForRespawn(start.AddMinutes(1) + HuntSpots.RespawnSearch));
        Assert.False(spots.NotFound());
    }

    [Fact]
    public void Three_rounds_stay_three_with_an_area_no_trip_reached()
    {
        var spots = new HuntSpots(3);
        Assert.True(spots.TravelFailed(false));
        var searches = 1;
        while (spots.NotFound()) searches++;
        Assert.Equal(6, searches);
    }

    [Fact]
    public void Without_a_drop_one_round_ends_at_the_last_area()
    {
        var spots = new HuntSpots(3, rounds: 1);
        var searches = 1;
        while (spots.NotFound()) searches++;
        Assert.Equal(3, searches);
    }
}
