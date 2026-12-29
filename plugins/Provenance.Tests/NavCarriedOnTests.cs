using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;
using static Provenance.Tests.LedgeCases;

namespace Provenance.Tests;

/// <summary>A walk off an edge whose speed carries it on past where the way turns.</summary>
public class NavCarriedOnTests
{
    /// <summary>A way that turns off sharply under the edge; the character goes straight on over it at this speed and comes down at <paramref name="landing"/>.</summary>
    /// <param name="foot">How far beside the walk's own line the foot of the edge lies.</param>
    private static (Trip Trip, TripOrder Landed) OverTheEdge(float speed, float depth, Vector3 landing, GroundTo? groundTo, float foot = 0, bool mapChanges = false)
    {
        var below = new Vector3(foot, -depth, 11.5f);
        var trip = new Trip(new TripRequest(Vector3.Zero, new(12, -depth, 40), 1, false, true, speed > 8, false, false), 7, null, groundTo: groundTo);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, new(0, 0, 10), below, below + 12 * Vector3.UnitX, new(12, -depth, 40)], Drop: 1)], false, "", null), 0);
        var t = 0.0;
        TripSense Going(Vector3 at, byte state = 0) => Feet(t, at, state) with { Mounted = speed > 8 };
        for (; t * speed < 10.4; t += 1 / 30.0) Assert.True(trip.Tick(Going((float)t * speed * Vector3.UnitZ)).Move);
        trip.Tick(Going(new Vector3(0, -.1f, 10.6f), 2));
        t += .2;
        trip.Tick(Going(new Vector3(0, -.5f, 12f), 4));
        if (mapChanges) trip.MapChanged(t);
        t += .2;
        return (trip, trip.Tick(Going(landing)));
    }

    [Theory]
    [InlineData(12, 2f, 15.4f, true)] // a mount, as far on as its fall carries it
    [InlineData(6, 2f, 15.4f, false)] // further than anyone falls on foot
    [InlineData(6, 2f, 13.7f, true)]
    [InlineData(12, 2.4f, 17.2f, true)]
    [InlineData(12, 1f, 17.2f, false)] // a lower edge carries it less far
    public void A_level_landing_as_far_on_as_the_fall_carries_it_walks_on(float speed, float depth, float along, bool lands)
    {
        var (trip, landed) = OverTheEdge(speed, depth, new Vector3(0, -depth, along), (_, _) => true);
        Assert.Equal(lands ? 0 : 1, trip.Misses.Seen);
        Assert.Equal((lands, !lands), (landed.Move, landed.Replan));
        // On to the next corner, never back to the foot of the edge.
        if (lands) Assert.InRange(landed.Heading, Heading.Of(new(12, 0, 11.5f - along)) - .01f, Heading.Of(new(12, 0, 11.5f - along)) + .01f);
        Assert.Contains(lands ? "landed on the planned floor, carried on" : "missed", trip.TakeLedgeLine());
    }

    [Theory]
    [InlineData(0, 0, 15.4f, false)] // the map doesn't join it to the way
    [InlineData(0, 1, 15.4f, true)] // a floor higher up
    [InlineData(3, 0, 15.4f, true)] // not where the fall leads
    public void A_level_landing_beside_that_is_still_a_miss(float beside, float higher, float along, bool joined)
    {
        var (trip, landed) = OverTheEdge(12, 2, new Vector3(-beside, higher - 2, along), (_, _) => joined);
        Assert.Equal(1, trip.Misses.Seen);
        Assert.Equal((false, true), (landed.Move, landed.Replan));
    }

    [Fact]
    public void Carried_on_to_where_the_way_on_is_not_straight_it_plans_anew_and_counts_no_miss()
    {
        var at = new Vector3(0, -2, 15.4f);
        var (trip, landed) = OverTheEdge(12, 2, at, (from, _) => from != at);
        Assert.Equal((false, true), (landed.Move, landed.Replan));
        Assert.Equal(0, trip.Misses.Seen);
    }

    [Fact]
    public void The_fall_leads_the_way_the_character_was_going_not_the_way_the_route_steps_down()
    {
        // The foot of the edge lies two yalms to the side; the mount goes straight on.
        var (trip, landed) = OverTheEdge(12, 2, new Vector3(0, -2, 15.4f), (_, _) => true, foot: 2);
        Assert.Equal(0, trip.Misses.Seen);
        Assert.True(landed.Move);
    }

    [Fact]
    public void A_map_that_changed_in_the_air_is_asked_anew_after_being_carried_on_too()
    {
        var (trip, landed) = OverTheEdge(12, 2, new Vector3(0, -2, 15.4f), (_, _) => true, mapChanges: true);
        Assert.Equal((false, 0), (landed.Move, trip.Misses.Seen));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
    }
}
