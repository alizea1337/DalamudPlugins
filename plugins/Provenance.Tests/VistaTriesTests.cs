using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class VistaTriesTests
{
    private static VistaTries Flown() => new(dives: false, lands: true, walksIn: false);

    /// <summary>What is tried, one after another, while each try ends as given.</summary>
    private static List<VistaTry> Order(VistaTries tries, params TryEnd[] ends)
    {
        var order = new List<VistaTry> { tries.Now };
        foreach (var end in ends)
        {
            if (!tries.Next(end)) break;
            order.Add(tries.Now);
        }
        return order;
    }

    [Fact]
    public void A_landing_on_the_point_refused_in_planning_is_asked_for_again_after_the_ordinary_trip()
        => Assert.Equal([VistaTry.Inside, VistaTry.OnPoint, VistaTry.Trip, VistaTry.OnPointAfter],
            Order(Flown(), TryEnd.Refused, TryEnd.Refused, TryEnd.CantStand, TryEnd.Moved, TryEnd.Moved));

    [Theory]
    [InlineData(TryEnd.Moved)]
    [InlineData(TryEnd.CantStand)]
    public void A_landing_on_the_point_that_moved_the_character_is_this_vistas_only_one(TryEnd end)
        => Assert.Equal([VistaTry.Inside, VistaTry.OnPoint, VistaTry.Trip],
            Order(Flown(), TryEnd.Refused, end, TryEnd.CantStand));

    [Theory]
    [InlineData(TryEnd.Moved)]
    [InlineData(TryEnd.CantStand)]
    public void After_a_flight_into_the_area_that_moved_the_character_comes_the_ordinary_trip_and_then_the_point(TryEnd end)
        => Assert.Equal([VistaTry.Inside, VistaTry.Trip, VistaTry.OnPointAfter],
            Order(Flown(), end, TryEnd.CantStand, TryEnd.CantStand));

    [Fact]
    public void A_map_that_isnt_ready_uses_up_no_landing()
    {
        Assert.Equal([VistaTry.Inside, VistaTry.Trip, VistaTry.OnPointAfter], Order(Flown(), TryEnd.NotReady, TryEnd.CantStand));
        Assert.Equal([VistaTry.Inside, VistaTry.OnPoint, VistaTry.Trip, VistaTry.OnPointAfter],
            Order(Flown(), TryEnd.Refused, TryEnd.NotReady, TryEnd.CantStand));
    }

    [Theory]
    [InlineData(TryEnd.Refused)]
    [InlineData(TryEnd.NotReady)]
    [InlineData(TryEnd.Moved)]
    public void An_ordinary_trip_that_fails_is_the_end_as_ever(TryEnd end)
        => Assert.Equal([VistaTry.Trip], Order(new(dives: false, lands: true, walksIn: true), end));

    [Fact]
    public void Beside_the_vista_the_character_walks_in_first_and_lands_on_the_point_only_when_that_fails()
        => Assert.Equal([VistaTry.Trip, VistaTry.OnPointAfter],
            Order(new(dives: false, lands: true, walksIn: true), TryEnd.CantStand, TryEnd.CantStand));

    [Fact]
    public void A_vista_nothing_may_land_at_gets_the_ordinary_trip_alone()
        => Assert.Equal([VistaTry.Trip], Order(new(dives: false, lands: false, walksIn: false), TryEnd.CantStand));

    [Fact]
    public void A_dive_that_fails_goes_to_the_water_over_the_vista_and_lands_nowhere()
    {
        Assert.Equal([VistaTry.Dive, VistaTry.Trip], Order(new(dives: true, lands: false, walksIn: false), TryEnd.Moved, TryEnd.CantStand));
        // Down there but not inside: the visit's end is the vista's.
        Assert.Equal([VistaTry.Dive], Order(new(dives: true, lands: false, walksIn: false), TryEnd.CantStand));
    }

    [Fact]
    public void Down_just_outside_the_area_the_short_walk_inside_comes_before_the_next_flight()
    {
        var area = new VistaVolume(new Vector3(100, 20, 50), new Vector3(6, 2, 3), 0, false);
        Assert.True(VistaTries.StepsIn(area, new Vector3(106.4f, 20, 50)));
        Assert.True(VistaTries.StepsIn(area, new Vector3(100, 21, 55.9f)));
        // Farther off, or on other ground: the next way there.
        Assert.False(VistaTries.StepsIn(area, new Vector3(109.5f, 20, 50)));
        Assert.False(VistaTries.StepsIn(area, new Vector3(106.4f, 16, 50)));
    }

    [Fact]
    public void A_landing_as_near_the_edge_as_a_flight_plans_it_is_used_as_it_is()
    {
        // Landed 0.3 yalms inside the side wall: on a rock the ground map doesn't know there is no walk to a better place.
        var area = new VistaVolume(new Vector3(100, 20, 50), new Vector3(6, 2, 3), 0, false);
        var feet = new Vector3(105.7f, 20, 50);
        var visit = new VistaVisit(seatEmote: false);
        var now = DateTime.UnixEpoch;
        var mounted = true;
        var done = new List<VisitDo>();
        for (var tick = 0; tick < 100 && !done.Contains(VisitDo.Emote); tick++, now = now.AddSeconds(0.1))
        {
            var order = visit.Next(new VisitSeen(Recorded: false, area.Contains(feet), mounted, Still: true, Busy: false, WindowOpen: true,
                EmoteUsable: true, Walking: false, Seated: false), now);
            if (order == VisitDo.Dismount) mounted = false;
            if (order != VisitDo.Wait) done.Add(order);
        }
        Assert.Equal([VisitDo.Dismount, VisitDo.Emote], done);
    }
}
