using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// How much of a second way runs along the first: the share of its length within 3 yalms of the first's line. A second way is kept
/// only when it shares at most about 60 % of its length with the first.
/// </summary>
public class NavRouteOverlapTests
{
    private static readonly Vector3[] First = [Vector3.Zero, new(0, 0, 50), new(0, 0, 100)];

    [Fact]
    public void TheSameWayIsAllShared()
    {
        Assert.Equal(1f, RouteOverlap.Shared(First, First), 3);
        // Walked the other way round, with other corners: still the same line.
        Assert.Equal(1f, RouteOverlap.Shared(First, [new Vector3(0, 0, 100), new Vector3(0, 0, 20), Vector3.Zero]), 3);
        Assert.False(RouteOverlap.Different(First, First));
    }

    [Fact]
    public void AWayAlongsideWithinThreeYalmsIsSharedOneFurtherOutIsNot()
    {
        Assert.Equal(1f, RouteOverlap.Shared(First, [new Vector3(2.5f, 0, 0), new Vector3(2.5f, 0, 100)]), 3);
        Assert.Equal(0f, RouteOverlap.Shared(First, [new Vector3(5, 0, 0), new Vector3(5, 0, 100)]), 3);
        // Straight above on another floor is not the same way.
        Assert.Equal(0f, RouteOverlap.Shared(First, [new Vector3(0, 6, 0), new Vector3(0, 6, 100)]), 3);
        // In the air a flight's bows reach 8 yalms: a flight 6 yalms off is the same flight, one 12 off another.
        Assert.False(RouteOverlap.Different(First, [Vector3.Zero, new Vector3(6, 0, 50), new Vector3(0, 0, 100)], RouteOverlap.AirWithin));
        Assert.Equal(0f, RouteOverlap.Shared(First, [new Vector3(12, 0, 0), new Vector3(12, 0, 100)], RouteOverlap.AirWithin), 3);
    }

    [Fact]
    public void AWayThatSplitsOffHalfWayIsHalfShared()
    {
        // Along the first for 50 yalms, then 50 yalms off to the side.
        var second = new[] { Vector3.Zero, new Vector3(0, 0, 50), new Vector3(50, 0, 50) };
        Assert.InRange(RouteOverlap.Shared(First, second), 0.5f, 0.55f);
        Assert.True(RouteOverlap.Different(First, second));
    }

    [Fact]
    public void AWayRoundTheOtherSideOfAnObstacleIsDifferentOneThatHugsTheFirstIsNot()
    {
        // Round a pillar on the left, then round it on the right (20 yalms out at the middle).
        var left = new[] { Vector3.Zero, new Vector3(-20, 0, 50), new Vector3(0, 0, 100) };
        var right = new[] { Vector3.Zero, new Vector3(20, 0, 50), new Vector3(0, 0, 100) };
        Assert.True(RouteOverlap.Shared(left, right) < 0.15f);
        Assert.True(RouteOverlap.Different(left, right));
        // A bow of 2 yalms on the first: the same way.
        var bowed = new[] { Vector3.Zero, new Vector3(2, 0, 50), new Vector3(0, 0, 100) };
        Assert.False(RouteOverlap.Different(First, bowed));
        // 70 % of it alongside: too like the first.
        var mostly = new[] { Vector3.Zero, new Vector3(0, 0, 70), new Vector3(30, 0, 70) };
        Assert.InRange(RouteOverlap.Shared(First, mostly), 0.7f, 0.75f);
        Assert.False(RouteOverlap.Different(First, mostly));
    }

    [Fact]
    public void ADegenerateWayAddsNothing()
    {
        Assert.Equal(1f, RouteOverlap.Shared(First, [new Vector3(3, 0, 3)]));
        Assert.Equal(1f, RouteOverlap.Shared(First, [new Vector3(3, 0, 3), new Vector3(3, 0, 3)]));
        Assert.Equal(0f, RouteOverlap.Shared([], [Vector3.Zero, new Vector3(0, 0, 10)]));
        Assert.Equal(1f, RouteOverlap.Shared([new Vector3(0, 0, 5)], [new Vector3(0, 0, 4), new Vector3(0, 0, 6)]));
    }

    [Fact]
    public void ANeedlessCornerIsPulledStraightButAnObstaclesAndACrossingsCornersStay()
    {
        // A detour through a point to the side, where the straight way is open: pulled back onto the straight line.
        var open = RouteJoin.Straighten([Vector3.Zero, new Vector3(10, 0, 50), new Vector3(0, 0, 100)], new HashSet<int>(), (_, _) => true);
        Assert.Equal(new[] { Vector3.Zero, new Vector3(0, 0, 100) }, open.Points);
        Assert.Equal(new[] { 0, -1, 1 }, open.NewIndex);

        // A wall between the ends: the corner stays.
        var walled = RouteJoin.Straighten([Vector3.Zero, new Vector3(10, 0, 50), new Vector3(0, 0, 100)], new HashSet<int>(), (_, _) => false);
        Assert.Equal(3, walled.Points.Count);

        // Two corners round nothing both go.
        var two = RouteJoin.Straighten([Vector3.Zero, new Vector3(5, 0, 30), new Vector3(10, 0, 50), new Vector3(0, 0, 100)], new HashSet<int>(), (_, _) => true);
        Assert.Equal(new[] { Vector3.Zero, new Vector3(0, 0, 100) }, two.Points);

        // Round a pillar in the middle (the way from the start past the second corner hits it): only the needless first corner goes.
        var pillar = new Box3(new Vector3(-5, -1, 45), new Vector3(5, 1, 55));
        var round = RouteJoin.Straighten([Vector3.Zero, new Vector3(3, 0, 20), new Vector3(8, 0, 50), new Vector3(0, 0, 100)], new HashSet<int>(),
            (a, b) => !pillar.IntersectsSegment(a, b));
        Assert.Equal(new[] { Vector3.Zero, new Vector3(8, 0, 50), new Vector3(0, 0, 100) }, round.Points);

        // A crossing's corner is kept whatever the map says.
        var kept = RouteJoin.Straighten([Vector3.Zero, new Vector3(10, 0, 50), new Vector3(0, 0, 100)], new HashSet<int> { 1 }, (_, _) => true);
        Assert.Equal(3, kept.Points.Count);
    }

    [Fact]
    public void TheAvoidedLineCostsMoreNearItAndNothingFarOffOrAtItsEnds()
    {
        var line = new AvoidLine([Vector3.Zero, new Vector3(0, 0, 100)]);
        // Along the middle of the line: the most it adds.
        var on = line.Extra(new Vector3(0, 0, 40), new Vector3(0, 0, 60));
        Assert.Equal(AvoidLine.Factor * 20f, on, 1);
        // Half its width off: half as much.
        Assert.Equal(on / 2, line.Extra(new Vector3(AvoidLine.Width / 2, 0, 40), new Vector3(AvoidLine.Width / 2, 0, 60)), 1);
        // Beyond its width, on another floor, at its very ends: nothing.
        Assert.Equal(0f, line.Extra(new Vector3(AvoidLine.Width + 1, 0, 40), new Vector3(AvoidLine.Width + 1, 0, 60)));
        Assert.Equal(0f, line.Extra(new Vector3(0, 5, 40), new Vector3(0, 5, 60)));
        Assert.Equal(0f, line.Extra(Vector3.Zero, new Vector3(0, 0, 4)));
        // A step across it costs more than nothing, and never less than nothing anywhere.
        Assert.True(line.Extra(new Vector3(-20, 0, 50), new Vector3(20, 0, 50)) > 0);
        Assert.True(line.Extra(new Vector3(-3, 0, 2), new Vector3(3, 0, 98)) >= 0);
        // The points whose polygons it runs through: every 2 yalms, none at its ends (every way passes there).
        var samples = line.Samples().ToList();
        Assert.All(samples, p => Assert.InRange(p.Z, AvoidLine.Fade - 0.01f, 100 - AvoidLine.Fade + 0.01f));
        Assert.InRange(samples.Count, 44, 46);
    }
}
