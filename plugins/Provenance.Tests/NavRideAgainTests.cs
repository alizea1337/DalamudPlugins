using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>Mounting again after a lift, a ferry or a door, when the rest of the way is long enough for a trip to start on the mount.</summary>
public class NavRideAgainTests
{
    private const uint Zone = 128;
    private static readonly Vector3 Below = new(0, 0, 3), Above = new(0, 90, 3);
    private static readonly NavLink Lift = new(131092, Zone, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), Below, Above,
        131092, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");

    private static TripRequest Request(float rest, bool mayMount = true, bool mounted = false)
        => new(Vector3.Zero, Above + rest * Vector3.UnitZ, 1f, MayFly: false, MayMount: mayMount, Mounted: mounted, Flying: false, Diving: false);

    private static TripPlan OverTheLift(params float[] rest)
    {
        var legs = new List<TripLeg> { new(LegKind.Walk, [Vector3.Zero, Below]), TripLeg.Taking(Lift) };
        var from = Above;
        foreach (var yalms in rest)
        {
            legs.Add(new TripLeg(LegKind.Walk, [from, from + yalms * Vector3.UnitZ]));
            from += yalms * Vector3.UnitZ;
        }
        return new TripPlan(legs, false, "", null);
    }

    [Theory]
    [InlineData(39, false)]
    [InlineData(41, true)]
    public void TheEstimateRidesTheRestAfterALinkFromTheLengthATripMountsFor(float rest, bool rides)
    {
        var plan = TripTimeModel.Starting.Estimate(OverTheLift(rest), Request(rest));
        Assert.Equal(rides ? rest / 12f : rest / 6f, plan.Legs[2].Seconds, 2);
        Assert.Equal(rides ? 1.7 : 0, plan.Estimate![TripTimeKind.Mount], 2);
    }

    [Fact]
    public void WhereTheTripMayNotMountTheRestIsWalkedInTheEstimate()
        => Assert.Equal(20f, TripTimeModel.Starting.Estimate(OverTheLift(120), Request(120, mayMount: false)).Legs[2].Seconds, 2);

    [Fact]
    public void TwoWalksInARowCountTogether()
        => Assert.Equal([false, false, true, true], TripTimeModel.MountedOn(OverTheLift(25, 25), Request(50)));

    [Fact]
    public void AShortWalkToTheNextLinkStaysOnFoot()
    {
        var plan = OverTheLift(30);
        var second = Lift with { From = Above + 30 * Vector3.UnitZ, To = 30 * Vector3.UnitZ };
        plan = plan with { Legs = [.. plan.Legs, TripLeg.Taking(second), new TripLeg(LegKind.Walk, [second.To, second.To + 60 * Vector3.UnitZ])] };
        Assert.Equal([true, true, false, false, true], TripTimeModel.MountedOn(plan, Request(90, mounted: true)));
    }

    private static TripDriver AtTheLift(TripPlan plan, TripRequest request)
    {
        var d = new TripDriver(seed: 1);
        d.Go(request, Zone, 0);
        d.Planned(plan with { Legs = [.. plan.Legs.Skip(1)] }, 0);
        d.Tick(See(0, Below));
        Assert.Equal(TripPhase.Link, d.Trip!.Phase);
        return d;
    }

    private static NavWorld See(double t, Vector3 at, bool mounted = false) => new(new TripSense(t, at, 0, mounted, false, false, false), Zone);

    [Fact]
    public void AtTheFarEndTheTripMountsAndRidesTheWayItHas()
    {
        var d = AtTheLift(OverTheLift(100), Request(100));
        d.LinkTaken(3, Above, mayMount: true);
        Assert.Equal(TripPress.Mount, d.Tick(See(3.1, Above)).Press);
        Assert.Equal(TripPhase.Mount, d.Trip!.Phase);
        // The way it had, not a new search.
        Assert.Null(d.Tick(See(3.2, Above)).Plan);
        d.Tick(See(5, Above, mounted: true));
        var ride = d.Tick(See(5.1, Above, mounted: true));
        Assert.Equal(TripPhase.Walk, d.Trip.Phase);
        Assert.True(ride.Move);
        Assert.Equal(Above + 100 * Vector3.UnitZ, d.Trip.WayEnd);
    }

    [Theory]
    [InlineData(100, true, false)]
    [InlineData(30, true, true)]
    [InlineData(100, false, true)]
    public void ItWalksOnAsBeforeWhereTheGameTakesNoMountTheRestIsShortOrTheTripMayNot(float rest, bool tripMayMount, bool gameTakesIt)
    {
        var d = AtTheLift(OverTheLift(rest), Request(rest, tripMayMount));
        d.LinkTaken(3, Above, gameTakesIt);
        Assert.Equal(TripPhase.Walk, d.Trip!.Phase);
        Assert.True(d.Tick(See(3.1, Above)).Move);
    }

    [Fact]
    public void AMountRefusedTwiceLeavesTheWalk()
    {
        var d = AtTheLift(OverTheLift(100), Request(100));
        d.LinkTaken(3, Above, mayMount: true);
        for (var t = 3.1; t < 20 && d.Trip!.Phase != TripPhase.Walk; t += 0.1) d.Tick(See(t, Above));
        Assert.Equal(TripPhase.Walk, d.Trip!.Phase);
    }
}
