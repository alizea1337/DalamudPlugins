using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The ground search's own query filter (<see cref="NavFilter"/>): what a link costs (a jump 15 yalms more than its
/// length, a drop 5, a lift or a ferry its travel time and never its gil), links that failed this session,
/// the learned stuck spots' extra cost; and with none of those, the very answers of Detour's default
/// filter that the map used before.
/// </summary>
public class NavFilterTests
{
    protected virtual WaySearch Search => WaySearches.Default;

    // These fixtures supply exactly the links whose costs and filters are under test.
    private static readonly GroundSettings Small = GroundSettings.Game with { TileCells = 80, Jumps = new() { JumpAcross = 0, MaxDrop = 0 } };

    /// <summary>
    /// A walk three yalms wide in a U: two arms (x 0..3 and 17..20) from z 0 to <paramref name="length"/>, joined at the
    /// far end. From (1.5, 0, 1) to (18.5, 0, 1) one walks up one arm and down the other, about 2 x length + 14 yalms; a
    /// link straight across the gap between the arms is 15. Narrow, so the search's own measure (from the middle of one
    /// polygon edge to the next) is close to the true length.
    /// </summary>
    private static ZoneScene U(float length)
        => new ZoneScene.Builder().Floor(0, 0, 3, length, 0).Floor(17, 0, 20, length, 0).Floor(3, length - 3, 17, length, 0).Build();

    private static readonly Vector3 Start = new(1.5f, 0, 1), Goal = new(18.5f, 0, 1);

    /// <summary>A link across the gap between the arms (15 yalms).</summary>
    private static GroundLink Over(LinkKind kind, uint id = 1) => new(new Vector3(2, 0, 1.5f), new Vector3(17.5f, 0, 1.5f), kind, BothWays: false, id);

    private GroundMap Build(ZoneScene scene, params GroundLink[] links)
    {
        var map = new GroundMap(Small) { WaySearch = Search };
        var builder = new GroundTileBuilder(Small);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, Small)) map.Add(builder.Build(scene, tile, links));
        return map;
    }

    private static bool Took(GroundPath path, uint id) => path.Links.Any(l => l.Link == id);

    [Fact]
    public void AJumpThatSavesLessThanFifteenYalmsIsWalkedRound()
    {
        // About 27 yalms on foot; across, 15 (Detour's default filter took that). The jump saves only 12.
        using var map = Build(U(6.5f), Over(LinkKind.Jump));

        var path = map.FindPath(Start, Goal);

        Assert.Equal(PathEnd.Complete, path.End);
        Assert.False(Took(path, 1), $"walked round, got {path.Length:0.0} yalms with links [{string.Join(", ", path.Links)}]");
    }

    [Fact]
    public void AJumpThatSavesMoreThanFifteenYalmsIsTaken()
    {
        // About 54 yalms on foot; across, 15 plus the jump's 15.
        using var map = Build(U(20), Over(LinkKind.Jump));

        Assert.True(Took(map.FindPath(Start, Goal), 1));
    }

    [Fact]
    public void ADropCostsFiveYalmsMoreThanItsLength()
    {
        // About 25 yalms on foot (31 by Detour's measure, from the middle of one edge to the next), 15 + 5 across: taken. A jump the same way (15 + 15) is not.
        using var drop = Build(U(8.5f), Over(LinkKind.Drop));
        using var jump = Build(U(8.5f), Over(LinkKind.Jump));

        Assert.True(Took(drop.FindPath(Start, Goal), 1));
        Assert.False(Took(jump.FindPath(Start, Goal), 1));
        if (Search == WaySearch.Detour)
        {
            // By its measure the drop already pays beside a shorter way round.
            using var shorter = Build(U(6.5f), Over(LinkKind.Drop));
            Assert.True(Took(shorter.FindPath(Start, Goal), 1));
        }
        Assert.Equal(15f, NavFilter.JumpCost);
        Assert.Equal(5f, NavFilter.DropCost);
    }

    [Fact]
    public void ALiftCostsItsTravelTimeNotItsLength()
    {
        // The lift is 6 yalms long but takes a while (talk, menu, the ride): worth it only when the way round is long.
        using var shortWayRound = Build(U(20), Over(LinkKind.Lift));
        using var longWayRound = Build(U(45), Over(LinkKind.Lift));

        Assert.False(Took(shortWayRound.FindPath(Start, Goal), 1), "54 yalms on foot beat the lift's 72");
        Assert.True(Took(longWayRound.FindPath(Start, Goal), 1), "104 yalms on foot lose to it");
        // A ferry or a lift costs its time and nothing for its gil (the owner's rule): the same for any of them.
        Assert.Equal(NavFilter.InteractionSeconds(LinkKind.Lift) * NavFilter.RunSpeed, NavFilter.LinkCost(LinkKind.Lift, 6));
        Assert.Equal(300f, NavFilter.LinkCost(LinkKind.Transporter, 300), 3);
        Assert.Equal(NavFilter.LinkCost(LinkKind.Lift, 6), NavFilter.LinkCost(LinkKind.Lift, 20));
    }

    [Fact]
    public void ALinkThatFailedThisSessionIsNotTaken()
    {
        using var map = Build(U(20), Over(LinkKind.Drop, id: 7));

        Assert.True(Took(map.FindPath(Start, Goal), 7));
        var path = map.FindPath(Start, Goal, rules: new NavRules { BadLinks = new HashSet<uint> { 7 } });

        Assert.Equal(PathEnd.Complete, path.End);
        Assert.Empty(path.Links);
    }

    [Fact]
    public void AMovementRouteCanUseJumpsAndDropsWhileAPointOnlyWalkGoesRound()
    {
        using var jump = Build(U(20), Over(LinkKind.Jump));
        using var drop = Build(U(20), Over(LinkKind.Drop));
        var movement = new NavRules { Links = GroundLinkUse.Movement };
        var walking = new NavRules { Links = GroundLinkUse.WalkOver };

        Assert.True(Took(jump.FindPath(Start, Goal, rules: movement), 1));
        Assert.True(Took(drop.FindPath(Start, Goal, rules: movement), 1));
        Assert.False(Took(jump.FindPath(Start, Goal, rules: walking), 1));
        Assert.False(Took(drop.FindPath(Start, Goal, rules: walking), 1));
    }

    /// <summary>Adds a cost to every step that ends near a point: a learned stuck spot.</summary>
    private sealed class StuckAt(Vector3 at) : IStepCosts
    {
        public float Extra(Vector3 from, Vector3 to) => Vector2.Distance(new Vector2(to.X, to.Z), new Vector2(at.X, at.Z)) < 4 ? 50 : 0;
    }

    [Fact]
    public void ALearnedStuckSpotIsGoneRoundWhereThereIsAnotherWay()
    {
        // A wall across the middle with a way round at each end (z -14..-10 and 10..14).
        var scene = new ZoneScene.Builder().Floor(0, -14, 30, 14, 0).Block(new Vector3(11, -1, -10), new Vector3(13, 3, 10)).Build();
        using var map = Build(scene);
        var from = new Vector3(4, 0, 0);
        var to = new Vector3(24, 0, 0);

        var south = map.FindPath(from, to, rules: new NavRules { StepCosts = new StuckAt(new Vector3(12, 0, 12)) });
        var north = map.FindPath(from, to, rules: new NavRules { StepCosts = new StuckAt(new Vector3(12, 0, -12)) });

        Assert.Equal(PathEnd.Complete, south.End);
        Assert.All(south.Corners, c => Assert.True(c.Z < 5, $"round the other end, got {c}"));
        Assert.All(north.Corners, c => Assert.True(c.Z > -5, $"round the other end, got {c}"));
    }

    [Fact]
    public void ASecondWayKeepsAwayFromTheFirstsLineOnALinkStepToo()
    {
        // The drop across the gap is the first way (20 yalms against about 33 round the U). Looking for a second way that keeps away
        // from that line, the drop right on it costs as much more as walking along the line would: the way round is taken. (A U of 20,
        // about 54 round, is too far round for the avoid line's cost as tuned on real zones: a way 2.7 times as long is no second way.)
        using var map = Build(U(10), Over(LinkKind.Drop));
        var first = map.FindPath(Start, Goal);
        Assert.True(Took(first, 1));

        var second = map.FindPath(Start, Goal, rules: new NavRules { Avoid = new AvoidLine(first.Corners) });

        Assert.Equal(PathEnd.Complete, second.End);
        Assert.False(Took(second, 1), $"the drop on the first way's line was taken again: {second.Length:0.0} yalms");
        // The cost the search added stays out of the way's routing cost (what it costs to walk).
        Assert.Equal(second.Length, second.RoutingCost, 1);
    }

    [Fact]
    public void WithNoLinksOrCostsItAnswersAsDetoursDefaultFilterDid()
    {
        // Ground, a pool (swum, half as dear again), a ramp and a block: every polygon, and every step from one to the next.
        var scene = new ZoneScene.Builder()
            .Floor(0, 0, 10, 16, 4).Floor(22, 0, 40, 16, 4).Floor(10, 0, 22, 4, 4).Floor(10, 12, 22, 16, 4)
            .Floor(10, 4, 22, 12, 3.8f, Surfaces.Water).Floor(10, 4, 22, 12, 0)
            .Block(new Vector3(34, 4, 4), new Vector3(37, 6, 9))
            .Build();
        using var map = Build(scene);
        var costs = new float[DtDetour.DT_MAX_AREAS];
        System.Array.Fill(costs, 1f);
        costs[GroundTileBuilder.DetourWater] = Small.SwimCost;
        var before = new[]
        {
            (Filter: new DtQueryDefaultFilter((int)(GroundFlags.Walk | GroundFlags.Swim | GroundFlags.Link), 0, costs), Walk: false),
            (Filter: new DtQueryDefaultFilter((int)GroundFlags.Walk, (int)GroundFlags.Swim, costs), Walk: true),
        };

        var steps = map.Steps();
        Assert.Contains(steps, s => s.Poly.GetArea() == GroundTileBuilder.DetourWater);
        Assert.Contains(steps, s => s.Poly.GetArea() == GroundTileBuilder.DetourGround);
        foreach (var (old, walkOnly) in before)
        {
            var now = new NavFilter(Small, walkOnly);
            foreach (var s in steps)
            {
                Assert.Equal(old.PassFilter(s.Ref, s.Tile, s.Poly), now.PassFilter(s.Ref, s.Tile, s.Poly));
                Assert.Equal(old.PassFilter(s.NextRef, s.NextTile, s.NextPoly), now.PassFilter(s.NextRef, s.NextTile, s.NextPoly));
                Assert.Equal(old.GetCost(s.From, s.To, 0, s.Tile, s.Poly, s.Ref, s.Tile, s.Poly, s.NextRef, s.NextTile, s.NextPoly),
                    now.GetCost(s.From, s.To, 0, s.Tile, s.Poly, s.Ref, s.Tile, s.Poly, s.NextRef, s.NextTile, s.NextPoly));
            }
        }
        // And whole paths: round the pool on foot, as the water test has always found.
        Assert.True(map.FindPath(new Vector3(5, 4, 8), new Vector3(27, 4, 8)).Length > 24);
    }
}

/// <summary>The same with Detour's search, which answers where the any-angle one has no way.</summary>
public class NavFilterByDetourTests : NavFilterTests
{
    protected override WaySearch Search => WaySearch.Detour;
}
