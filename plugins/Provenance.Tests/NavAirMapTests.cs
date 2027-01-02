using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Xunit;

namespace Provenance.Tests;

public class NavAirMapTests
{
    /// <summary>The top of water one can dive into, as the game's files mark it.</summary>
    private const ulong DiveWater = Surfaces.Water | Surfaces.Switched;
    /// <summary>The wall (or lid) round a zone.</summary>
    private const ulong ZoneWall = Surfaces.KindZoneWall;

    /// <summary>
    /// A path must keep this far from everything solid, less what rounding may take: the map's margin, and near its two ends, where small
    /// columns count too (<see cref="AirSettings.Fine"/>), the half width of the body.
    /// </summary>
    private const float Clearance = 1.45f, NearEnds = 0.45f;
    /// <summary>Further than this across from both ends no small column counts: 32 yalms to the middle of a column, and from there to its corner.</summary>
    private const float FarFromEnds = 33.5f;

    private static ZoneScene.Builder Ground(float y = 0, float size = 60)
        => new ZoneScene.Builder().Floor(0, 0, size, size, y);

    /// <summary>A room closed on all six sides, its walls one yalm thick.</summary>
    private static ZoneScene.Builder Room(ZoneScene.Builder world, Vector3 min, Vector3 max)
    {
        world.Block(min, new Vector3(max.X, min.Y + 1, max.Z));
        world.Block(new Vector3(min.X, max.Y - 1, min.Z), max);
        world.Block(min, new Vector3(min.X + 1, max.Y, max.Z));
        world.Block(new Vector3(max.X - 1, min.Y, min.Z), max);
        world.Block(min, new Vector3(max.X, max.Y, min.Z + 1));
        world.Block(new Vector3(min.X, min.Y, max.Z - 1), max);
        return world;
    }

    private static List<Vector3> Corners(AirPath path) => path.Points.Select(p => p.Position).ToList();

    /// <summary>Holds a finished path to the triangles themselves and to the map's own word.</summary>
    /// <param name="throughGap">There is no way but one through a gap only small columns open: they count all along it.</param>
    private static void Sound(ZoneScene scene, AirMap map, AirPath path, Vector3 from, Vector3 to, bool throughGap = false)
    {
        Assert.True(path.Complete, $"no route: {path.Reason}");
        Assert.Equal(from, path.Points[0].Position);
        Assert.Equal(to, path.Points[^1].Position);
        for (var i = 1; i < path.Points.Count; i++)
        {
            if (path.Points[i - 1].Medium != path.Points[i].Medium) continue; // through the water's top, straight up or down
            Assert.True(map.Clear(path.Points[i - 1].Position, path.Points[i].Position), $"leg {i} is not free on the map");
        }
        var judge = new AirProof(scene);
        var proof = judge.Check(Corners(path));
        Assert.Equal(0, proof.Crossings);
        Assert.Equal(0, proof.UnderGround);
        var least = map.Settings.Fine > 0 ? NearEnds : Clearance;
        Assert.True(proof.Clearance >= least, $"comes within {proof.Clearance} of something solid at {proof.Worst}");
        if (least == Clearance || throughGap) return;
        for (var i = 1; i < path.Points.Count; i++)
        {
            Vector3 a = path.Points[i - 1].Position, b = path.Points[i].Position;
            var pieces = (int)MathF.Ceiling(Vector3.Distance(a, b));
            for (var k = 0; k <= pieces; k++)
            {
                var at = Vector3.Lerp(a, b, (float)k / Math.Max(1, pieces));
                if (Across(at, from) <= FarFromEnds || Across(at, to) <= FarFromEnds) continue;
                Assert.True(judge.Clearance(at) >= Clearance, $"far from its ends the way comes within {judge.Clearance(at)} of something solid at {at}");
            }
        }

        static float Across(Vector3 p, Vector3 q) => Vector2.Distance(new(p.X, p.Z), new(q.X, q.Z));
    }

    [Theory]
    [InlineData(2f, 38f)]
    [InlineData(1.5f, 27.5f)]
    public void ALineGrazingAClosedGridCornerChecksBothAdjacentColumns(float cell, float corner)
    {
        var scene = Ground(size: 60 * cell)
            .Block(new(20 * cell + 0.2f, 0, 20 * cell + 0.2f), new(30 * cell, 40, 30 * cell)).Build();
        var map = AirMapBuilder.Build(scene, new AirSettings { Cell = cell, Fine = 0 });
        var a = new Vector3(corner - cell / 2, 15, corner + 3.5f * cell);
        var b = new Vector3(corner + cell / 2, 15, corner - 3.5f * cell);
        // Crossing one column boundary in X and seven in Z, the fourth Z step touches
        // the blocked cell at the very same time as the X step.
        Assert.Equal(-1, map.RegionAt((a + b) / 2));
        Assert.False(map.Clear(a, b));
        Assert.False(map.Clear(b, a));
        Assert.Null(map.FreeAbove(a, b));
        var detour = map.Find(a, b);
        Sound(scene, map, detour, a, b);
        Assert.True(detour.Points.Count > 2);
        Assert.True(map.Clear(a - Vector3.UnitX * 0.01f, b - Vector3.UnitX * 0.01f));
    }

    [Fact]
    public void OverAFlatFloorThePathIsOneStraightLeg()
    {
        var scene = Ground().Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(10, 5, 10), to = new(50, 8, 44);
        var path = map.Find(from, to);

        Sound(scene, map, path, from, to);
        Assert.Equal(2, path.Points.Count);
        Assert.Equal(Vector3.Distance(from, to), path.Length, 3);
        Assert.Equal(0, path.Settled);
    }

    [Fact]
    public void AWallIsPassedOverOrRoundNeverThrough()
    {
        var scene = Ground().Block(new Vector3(28, 0, 10), new Vector3(32, 20, 50)).Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(10, 3, 30), to = new(50, 3, 30);
        Assert.False(map.Clear(from, to));
        var path = map.Find(from, to);

        Sound(scene, map, path, from, to);
        Assert.True(path.Points.Count > 2);
        Assert.True(path.Length > 40 && path.Length < 90, $"length {path.Length}");
    }

    /// <summary>The largest turn across (in degrees) at any corner of a path, legs shorter than a third of a yalm passed over.</summary>
    private static double LargestTurnAcross(AirPath path)
    {
        var p = Corners(path);
        var largest = 0.0;
        for (var i = 1; i < p.Count - 1; i++)
        {
            var a = new Vector2(p[i].X - p[i - 1].X, p[i].Z - p[i - 1].Z);
            var b = new Vector2(p[i + 1].X - p[i].X, p[i + 1].Z - p[i].Z);
            if (a.Length() < 0.3f || b.Length() < 0.3f) continue;
            largest = Math.Max(largest, Math.Abs(Math.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b))) * 180 / Math.PI);
        }
        return largest;
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(3f)]
    public void AWayThatSkimsAnObstaclesTopClimbsOverItsTallerPartRatherThanSteppingRoundIt(float rise)
    {
        // A wall across the whole zone, a part of it a few yalms taller where the straight way crosses (Issue #58: in Garlemald the
        // way stepped sideways round the taller part of a structure it skimmed, a hook the mount stopped twice for). A few yalms higher,
        // the straight way is free.
        var scene = Ground(0, 120).Block(new Vector3(40, 0, 0), new Vector3(56, 10, 120))
            .Block(new Vector3(44, 10, 30), new Vector3(52, 10 + rise, 38)).Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(5, 8, 30), to = new(115, 6, 31);
        var path = map.Find(from, to);

        Sound(scene, map, path, from, to);
        Assert.True(LargestTurnAcross(path) <= 10, $"steps round it: {string.Join(" > ", Corners(path))}");
        // Over it with no corner the trip would hold the mount at (more than 25 degrees, across and up together).
        var p = Corners(path);
        for (var i = 1; i < p.Count - 1; i++)
        {
            var turn = Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(p[i] - p[i - 1]), Vector3.Normalize(p[i + 1] - p[i])), -1f, 1f)) * 180 / Math.PI;
            Assert.True(turn <= 25, $"turns {turn:0} degrees at {p[i]}: {string.Join(" > ", p)}");
        }
    }

    /// <summary>The largest turn (in degrees, across and up together) at any corner of a path, legs shorter than a third of a yalm passed over.</summary>
    private static double LargestTurn(AirPath path)
    {
        var p = Corners(path);
        var largest = 0.0;
        for (var i = 1; i < p.Count - 1; i++)
        {
            Vector3 a = p[i] - p[i - 1], b = p[i + 1] - p[i];
            if (a.Length() < 0.3f || b.Length() < 0.3f) continue;
            largest = Math.Max(largest, Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f)) * 180 / Math.PI);
        }
        return largest;
    }

    [Fact]
    public void ACornerTheMountWouldStopAtByTwoTallPostsIsEasedOutOnSmoothRamps()
    {
        // After the lamp posts on the beach at Costa del Sol (Eastern La Noscea): two posts eleven yalms tall, staggered, near the
        // take-off, a low bank to the south and a wall to the north. There the search wove between the posts, two corners of some 80
        // degrees; here it steps south over the bank, a corner of 28: both beyond the 25 degrees the trip holds the mount to turn at.
        // The take-off twenty yalms back leaves too little room for one straight ramp over the posts without such a corner.
        var scene = Ground(0, 120)
            .Block(new Vector3(40, 0, 33), new Vector3(41, 11, 34))
            .Block(new Vector3(47, 0, 36), new Vector3(48, 11, 37))
            .Block(new Vector3(30, 0, 22), new Vector3(60, 4, 28))
            .Block(new Vector3(42, 0, 41), new Vector3(52, 30, 60))
            .Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(20, 2, 30), to = new(115, 2, 36);
        var path = map.Find(from, to);

        Sound(scene, map, path, from, to);
        Assert.True(LargestTurn(path) <= 25, $"turns {LargestTurn(path):0} degrees: {string.Join(" > ", Corners(path))}");
    }

    [Fact]
    public void ALowWallIsFlownOver()
    {
        // Long and low: over it is far shorter than round it.
        var scene = Ground().Block(new Vector3(28, 0, -200), new Vector3(32, 6, 260)).Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(10, 3, 30), to = new(50, 3, 30);
        var path = map.Find(from, to);

        Sound(scene, map, path, from, to);
        Assert.True(path.Points.Max(p => p.Position.Y) >= 7.5f);
        Assert.True(path.Length < 46, $"length {path.Length}");
    }

    [Fact]
    public void InsideAndOutsideOfAClosedRoomAreDifferentRegions()
    {
        var scene = Room(Ground(), new Vector3(20, 0, 20), new Vector3(40, 12, 40)).Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 inside = new(30, 6, 30), outside = new(8, 6, 8);

        Assert.True(map.RegionAt(inside) >= 0);
        Assert.True(map.RegionAt(outside) >= 0);
        Assert.NotEqual(map.RegionAt(inside), map.RegionAt(outside));
        var path = map.Find(outside, inside);
        Assert.Equal(AirEnd.NoRoute, path.End);
        Assert.Equal(AirReason.DifferentRegions, path.Reason);
        Assert.Empty(path.Points);
        Assert.Equal(0, path.Settled); // known at once, without a search

        // Inside the room one still gets about.
        Vector3 corner = new(25, 4, 35);
        Sound(scene, map, map.Find(inside, corner), inside, corner);
        // And a snap that must be reachable from outside does not land inside.
        Assert.True(map.Snap(new Vector3(30, 6, 30), AirMode.Fly, outside, out var snapped));
        Assert.Equal(map.RegionAt(outside), map.RegionAt(snapped));
    }

    /// <summary>A hall 40 yalms wide under a roof on open land. Its only door (z 40) is high enough to ride through and too low to fly through.</summary>
    [Theory]
    [InlineData(-250f)] // behind the hall
    [InlineData(330f)]  // on the door's side
    public async Task ATripFromUnderARoofRidesOutToTheOpenAndFliesFromThere(float goalZ)
    {
        var scene = new ZoneScene.Builder().Floor(-60, -300, 120, 400, 0)
            .Block(new(8, 0, 0), new(10, 14, 40)).Block(new(50, 0, 0), new(52, 14, 40)).Block(new(8, 0, 0), new(52, 14, 2))
            .Block(new(8, 0, 38), new(28, 14, 40)).Block(new(32, 0, 38), new(52, 14, 40)).Block(new(28, 3.5f, 38), new(32, 14, 40))
            .Block(new(8, 13, 0), new(52, 14, 40)).Build();
        var air = AirMapBuilder.Build(scene);
        using var ground = new GroundMap(GroundSettings.Game);
        var tiles = new GroundTileBuilder(ground.Settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, ground.Settings)) ground.Add(tiles.Build(scene, tile));
        var maps = new LoadedTripMaps(ground, air, ZoneFixes.Empty);
        var request = new TripRequest(new(30, 0, 10), new(30, 0, goalZ), 1.5f, true, true, false, false, false);

        var plan = await TripPlanner.Plan(maps, request, CancellationToken.None);

        Assert.Null(plan.Failure);
        Assert.Equal([LegKind.Walk, LegKind.Fly], plan.Legs.Take(2).Select(l => l.Kind));
        Assert.InRange(plan.Legs[0].Length, 25, 70); // out of the door, not all the way
        Assert.True(plan.Legs[0].Points[^1].Z > 40);
        // Planned again at the exit it takes off there: no second ride, and never back inside.
        var exit = plan.Legs[0].Points[^1];
        var on = await TripPlanner.Plan(maps, request with { From = exit }, CancellationToken.None);
        Assert.Null(on.Failure);
        Assert.Equal(LegKind.Fly, on.Legs[0].Kind);
        // Without a mount the whole way is walked.
        var foot = await TripPlanner.Plan(maps, request with { Mounted = false, MayMount = false }, CancellationToken.None);
        Assert.Null(foot.Failure);
        Assert.DoesNotContain(foot.Legs, l => l.Kind == LegKind.Fly);
        // A quick teleporter beside the character that comes out at the goal beats riding out.
        var pad = new NavLink(131093, 128, LinkTableKind.Teleporter, new LinkHolder(LinkTrigger.Npc, 1003598), new(30, 0, 12), new(30, 0, goalZ - 3),
            0, 0, 0, 0, [], false, 0, false, 0, "pad");
        var linked = await TripPlanner.Plan(maps, request, CancellationToken.None, [pad], new TripVariation(1, Exact: true),
            new TripTimeModel { LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Transporter] = 3f } });
        Assert.Contains(linked.Legs, l => l.Link == pad);
    }

    /// <summary>The same hall with another behind its door, 48 yalms deep: the open is only behind the second one's door (z 88).</summary>
    [Fact]
    public async Task ATripThroughTwoHallsRidesOutOfBothBeforeItFlies()
    {
        var scene = new ZoneScene.Builder().Floor(-60, -300, 120, 400, 0)
            .Block(new(8, 0, 0), new(10, 14, 88)).Block(new(50, 0, 0), new(52, 14, 88)).Block(new(8, 0, 0), new(52, 14, 2))
            .Block(new(8, 0, 38), new(28, 14, 40)).Block(new(32, 0, 38), new(52, 14, 40)).Block(new(28, 3.5f, 38), new(32, 14, 40))
            .Block(new(8, 0, 86), new(28, 14, 88)).Block(new(32, 0, 86), new(52, 14, 88)).Block(new(28, 3.5f, 86), new(32, 14, 88))
            .Block(new(8, 13, 0), new(52, 14, 88)).Build();
        using var ground = new GroundMap(GroundSettings.Game);
        var tiles = new GroundTileBuilder(ground.Settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, ground.Settings)) ground.Add(tiles.Build(scene, tile));
        var maps = new LoadedTripMaps(ground, AirMapBuilder.Build(scene), ZoneFixes.Empty);

        var plan = await TripPlanner.Plan(maps, new TripRequest(new(30, 0, 10), new(30, 0, -250), 1.5f, true, true, false, false, false), CancellationToken.None);

        Assert.Null(plan.Failure);
        Assert.Equal([LegKind.Walk, LegKind.Fly], plan.Legs.Take(2).Select(l => l.Kind));
        Assert.InRange(plan.Legs[0].Points[^1].Z, 88, 110);
    }

    /// <summary>In game the flight map keeps only air that joins the zone's open sky: in a cave there is none at all.</summary>
    [Fact]
    public async Task ATripFromACaveTheFlightMapLeavesOutRidesOutTooAndFlies()
    {
        var scene = new ZoneScene.Builder().Floor(-60, -300, 120, 400, 0)
            .Block(new(8, 0, 0), new(10, 24, 40)).Block(new(50, 0, 0), new(52, 24, 40)).Block(new(8, 0, 0), new(52, 24, 2))
            .Block(new(8, 0, 38), new(28, 24, 40)).Block(new(32, 0, 38), new(52, 24, 40)).Block(new(28, 3.5f, 38), new(32, 24, 40))
            .Block(new(8, 23, 0), new(52, 24, 40)).Build();
        using var ground = new GroundMap(GroundSettings.Game);
        var tiles = new GroundTileBuilder(ground.Settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, ground.Settings)) ground.Add(tiles.Build(scene, tile));
        var air = AirMapBuilder.Build(scene, null, [new Vector3(0, 1, -200)], out _, aetheryteSeeds: true);
        var maps = new LoadedTripMaps(ground, air, ZoneFixes.Empty);
        Assert.Null(maps.Lift(new(30, 1, 20), AirMode.Fly));

        var plan = await TripPlanner.Plan(maps, new TripRequest(new(30, 0, 20), new(30, 0, -250), 1.5f, true, true, false, false, false), CancellationToken.None);

        Assert.Null(plan.Failure);
        Assert.Equal([LegKind.Walk, LegKind.Fly], plan.Legs.Take(2).Select(l => l.Kind));
        Assert.InRange(plan.Legs[0].Points[^1].Z, 40, 70);
    }

    /// <summary>Two halls with their doors facing each other, 360 yalms apart, and the goal deep in the second one.</summary>
    [Fact]
    public async Task ATripFromOneHallIntoAnotherFliesTheLongPartInBetween()
    {
        var scene = new ZoneScene.Builder().Floor(-60, -60, 180, 560, 0)
            .Block(new(8, 0, 0), new(10, 24, 40)).Block(new(50, 0, 0), new(52, 24, 40)).Block(new(8, 0, 0), new(52, 24, 2))
            .Block(new(8, 0, 38), new(28, 24, 40)).Block(new(32, 0, 38), new(52, 24, 40)).Block(new(28, 3.5f, 38), new(32, 24, 40))
            .Block(new(8, 23, 0), new(52, 24, 40))
            .Block(new(8, 0, 400), new(10, 24, 490)).Block(new(50, 0, 400), new(52, 24, 490)).Block(new(8, 0, 488), new(52, 24, 490))
            .Block(new(8, 0, 400), new(28, 24, 402)).Block(new(32, 0, 400), new(52, 24, 402)).Block(new(28, 3.5f, 400), new(32, 24, 402))
            .Block(new(8, 23, 400), new(52, 24, 490)).Build();
        using var ground = new GroundMap(GroundSettings.Game);
        var tiles = new GroundTileBuilder(ground.Settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, ground.Settings)) ground.Add(tiles.Build(scene, tile));
        var maps = new LoadedTripMaps(ground, AirMapBuilder.Build(scene), ZoneFixes.Empty);

        var plan = await TripPlanner.Plan(maps, new TripRequest(new(30, 0, 10), new(30, 0, 450), 1.5f, true, true, false, false, false), CancellationToken.None);

        Assert.Null(plan.Failure);
        Assert.Equal([LegKind.Walk, LegKind.Fly], plan.Legs.Take(2).Select(l => l.Kind));
        Assert.InRange(plan.Legs[0].Points[^1].Z, 40, 70); // flown from the first door, not ridden to the second
    }

    /// <summary>A wall right across the world with a tunnel through it, <paramref name="height"/> yalms high.</summary>
    private static ZoneScene Tunnel(float height)
        => new ZoneScene.Builder().Floor(-60, -300, 120, 360, 0)
            .Block(new Vector3(26, 0, -300), new Vector3(34, 80, 24))
            .Block(new Vector3(26, 0, 36), new Vector3(34, 80, 360))
            .Block(new Vector3(26, height, 24), new Vector3(34, 80, 36))
            .Build();

    [Fact]
    public void TheMapTellsTheFreeHeightAboveALine()
    {
        // A floor with a roof 12 yalms up over its middle third (x 20 to 40), open sky elsewhere.
        var scene = Ground().Block(new Vector3(20, 12, 0), new Vector3(40, 13, 60)).Build();
        var map = AirMapBuilder.Build(scene);
        var margin = map.Settings.Margin;
        // Under the roof: up to its underside less the margin, from the line's highest point in any column (a rising line).
        var under = map.FreeAbove(new Vector3(24, 3, 30), new Vector3(36, 5, 30));
        Assert.NotNull(under);
        Assert.InRange(under.Value, 12 - margin - 5 - 0.3f, 12 - margin - 5 + 0.05f);
        // Raised by that much the line is still clear; by a yalm more it isn't.
        Assert.True(map.Clear(new Vector3(24, 3 + under.Value, 30), new Vector3(36, 5 + under.Value, 30)));
        Assert.False(map.Clear(new Vector3(24, 4 + under.Value, 30), new Vector3(36, 6 + under.Value, 30)));
        // A line that passes under the roof's edge from the open: the roof decides.
        Assert.InRange(map.FreeAbove(new Vector3(5, 3, 30), new Vector3(30, 3, 30))!.Value, 12 - margin - 3 - 0.3f, 12 - margin - 3 + 0.05f);
        // In the open: far more (the map's headroom over the highest solid).
        Assert.True(map.FreeAbove(new Vector3(5, 3, 5), new Vector3(15, 3, 50)) > 20);
        // The same whichever end is named first; none for a line that isn't free.
        Assert.Equal(under, map.FreeAbove(new Vector3(36, 5, 30), new Vector3(24, 3, 30)));
        Assert.Null(map.FreeAbove(new Vector3(30, 12.5f, 30), new Vector3(30, 20, 40)));
    }

    [Fact]
    public void ATunnelHighEnoughIsUsed()
    {
        var scene = Tunnel(8);
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(10, 3, 12), to = new(50, 3, 48);
        var path = map.Find(from, to);

        Sound(scene, map, path, from, to);
        Assert.True(path.Points.All(p => p.Position.Y < 8), "the path left the tunnel's height");
        Assert.True(path.Length < 70, $"length {path.Length}");
    }

    [Fact]
    public void ATunnelTooLowIsNotUsed()
    {
        var scene = Tunnel(2.5f);
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(10, 3, 12), to = new(50, 3, 48);
        var path = map.Find(from, to);

        Sound(scene, map, path, from, to);
        Assert.True(path.Points.Max(p => p.Position.Y) > 80, "the only way is over the wall");
    }

    [Fact]
    public void NothingIsFreeBelowAOneSidedFloor()
    {
        var scene = Ground(y: 10).Build();
        var map = AirMapBuilder.Build(scene);

        Assert.Equal(-1, map.RegionAt(new Vector3(30, 5, 30)));
        Assert.Equal(-1, map.RegionAt(new Vector3(30, -15, 30)));
        Assert.True(map.RegionAt(new Vector3(30, 15, 30)) >= 0);
        var stretches = new List<AirInterval>();
        var (columnsX, columnsZ) = map.Size;
        for (var z = 0; z < columnsZ; z++)
            for (var x = 0; x < columnsX; x++)
            {
                var centre = map.Origin + new Vector2(x + 0.5f, z + 0.5f) * map.Settings.Cell;
                if (centre.X < 0 || centre.X > 60 || centre.Y < 0 || centre.Y > 60) continue;
                map.Column(x, z, stretches);
                Assert.All(stretches, s => Assert.True(s.Low >= 11.5f - 0.001f, $"free at {s.Low} under the floor"));
            }

        // A spot under the floor is lifted into the air above it.
        Assert.True(map.Snap(new Vector3(30, 5, 30), AirMode.Fly, out var free));
        Assert.True(free.Y >= 11.5f);
        Assert.Equal(AirReason.GoalNotFree, map.Find(new Vector3(30, 15, 30), new Vector3(30, 5, 30)).Reason);
        Assert.Equal(AirReason.StartNotFree, map.Find(new Vector3(30, 5, 30), new Vector3(30, 15, 30)).Reason);
    }

    [Fact]
    public void TheFloorUnderAFreePointIsWhereItsFreeSpaceStandsOn()
    {
        // A floor at 10 with a table top at 14 (4 by 4) on it: over the table the floor is the table's top.
        var scene = Ground(y: 10).Block(new Vector3(28, 10, 28), new Vector3(32, 14, 32)).Build();
        var map = AirMapBuilder.Build(scene);

        Assert.Equal(10f, map.FloorUnder(new Vector3(10, 20, 10))!.Value, 1);
        Assert.Equal(14f, map.FloorUnder(new Vector3(30, 20, 30))!.Value, 1);
        // Not in free space: no answer.
        Assert.Null(map.FloorUnder(new Vector3(10, 5, 10)));
    }

    [Fact]
    public void ALevelUnderAnotherLevelIsFreeThoughItsCeilingIsTheUndersideOfAFloor()
    {
        // The upper level is a floor without an underside, as the game's zones have them.
        var scene = Ground().Floor(20, 0, 60, 60, 30).Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 open = new(8, 10, 30), under = new(45, 10, 30), over = new(45, 40, 30);

        Assert.Equal(map.RegionAt(open), map.RegionAt(under));
        Assert.Equal(-1, map.RegionAt(new Vector3(45, 29, 30))); // the margin under the upper floor
        var path = map.Find(open, under);
        Sound(scene, map, path, open, under);
        // The check against the triangles knows the difference between a level under a level and the inside of the ground.
        var proof = new AirProof(scene).Check(Corners(path));
        Assert.True(proof.Roofed > 0);
        Assert.Equal(0, proof.UnderGround);
        Sound(scene, map, map.Find(under, over), under, over);
    }

    [Fact]
    public void OverAFloorNobodyCanBeOnNothingIsFreeUnderTheGround()
    {
        // The flat sheet that lies under whole zones: no kind of surface, no landing.
        var sheet = Surfaces.LandingBarred | 0x7000;
        var scene = Ground().Floor(-40, -40, 100, 100, -20, sheet).Build();
        var map = AirMapBuilder.Build(scene);
        Assert.True(Surfaces.IsDeadFloor(sheet));
        Assert.False(Surfaces.IsDeadFloor(0x7004));
        Assert.Equal(-1, map.RegionAt(new Vector3(30, -10, 30)));  // between the sheet and the ground
        Assert.Equal(-1, map.RegionAt(new Vector3(30, -30, 30)));  // under the sheet
        Assert.True(map.RegionAt(new Vector3(30, 10, 30)) >= 0);
        Assert.True(map.RegionAt(new Vector3(-20, -10, 30)) >= 0); // beside the ground, over the sheet under the open sky

        // The same sheet a hand's breadth over the ground (some zones mark ground one may not land on that way)
        // shuts nothing, lid or no lid over the zone.
        var marked = Ground().Floor(0, 0, 60, 60, 0.3f, sheet);
        marked.Place(marked.Mesh(
                new[] { new Vector3(-20, 80, -20), new Vector3(80, 80, -20), new Vector3(80, 80, 80), new Vector3(-20, 80, 80) },
                new[] { 0, 2, 1, 0, 3, 2 }, ZoneWall), Matrix4x4.Identity, origin: ColliderOrigin.Invisible);
        Assert.True(AirMapBuilder.Build(marked.Build()).RegionAt(new Vector3(30, 10, 30)) >= 0);

        // The same sheet as a floor one can be on makes a level of its own under the ground.
        var level = AirMapBuilder.Build(Ground().Floor(-40, -40, 100, 100, -20).Build());
        Assert.True(level.RegionAt(new Vector3(30, -10, 30)) >= 0);
    }

    [Fact]
    public void AMapBuiltForItsPlacesKeepsOnlyWhatBelongsToThem()
    {
        var scene = Room(Ground(), new Vector3(20, 0, 20), new Vector3(40, 12, 40)).Build();
        Vector3 inside = new(30, 6, 30), outside = new(8, 6, 8), far = new(52, 9, 50);
        var whole = AirMapBuilder.Build(scene);
        var kept = AirMapBuilder.Build(scene, null, new[] { outside }, out var stats);

        Assert.True(stats.Kept < stats.Places);
        Assert.Equal(whole.PlaceCount, stats.Places);
        Assert.Equal(-1, kept.RegionAt(inside));
        Assert.True(kept.RegionAt(outside) >= 0);
        Assert.Single(kept.Regions);
        Assert.Equal(AirReason.GoalNotFree, kept.Find(outside, inside).Reason);
        // The same way round the room on both maps (not corner for corner: the smaller map plans on its own grid).
        Sound(scene, kept, kept.Find(outside, far), outside, far);
        // On small columns the two grids round the corners of the room a little further apart.
        Assert.InRange(kept.Find(outside, far).Length / whole.Find(outside, far).Length, 0.95f, 1.07f);
        var coarse = new AirSettings { Fine = 0 };
        Assert.InRange(AirMapBuilder.Build(scene, coarse, new[] { outside }, out _).Find(outside, far).Length
            / AirMapBuilder.Build(scene, coarse).Find(outside, far).Length, 0.95f, 1.05f);

        // Cutting a finished map down gives the same map.
        var cut = whole.Keep(new[] { outside });
        Assert.Equal(kept.Bounds, cut.Bounds);
        Assert.Equal(kept.PlaceCount, cut.PlaceCount);
        Assert.Equal(kept.Regions, cut.Regions);
        Assert.Equal(kept.Find(outside, far).Points, cut.Find(outside, far).Points);
        // The room is too small to count as more than a pocket: a point in it keeps the nearest real space instead.
        Assert.Equal(-1, AirMapBuilder.Build(scene, null, new[] { inside }, out _).RegionAt(inside));
        // Told that so small a space counts, the room alone is kept; and a map cut down reads back as it was written.
        var room = AirMapBuilder.Build(scene, new AirSettings { SnapRegion = 8 }, new[] { inside }, out _);
        Assert.True(room.RegionAt(inside) >= 0);
        Assert.Equal(-1, room.RegionAt(outside));
        using var stream = new MemoryStream();
        room.Save(stream);
        stream.Position = 0;
        var back = AirMap.Load(stream);
        Assert.Equal(room.Bounds, back.Bounds);
        Assert.Equal(room.Regions, back.Regions);
        // Points with nothing free near them keep everything.
        Assert.Equal(whole.PlaceCount, AirMapBuilder.Build(scene, null, new[] { new Vector3(30, -500, 30) }, out _).PlaceCount);
    }

    [Theory]
    [InlineData(ColliderOrigin.Terrain)]
    [InlineData(ColliderOrigin.Part)]
    public void AnAetheryteInACaveKeepsTheCaveAndItsLakeBelowASingleSidedRoof(ColliderOrigin roofOrigin)
    {
        // The upper ground is a single sheet, as on stacked levels in the game. The crystal
        // reaches almost to it. Sky through the roof is closer than free air beside the crystal.
        var world = Ground()
            .Floor(12, 12, 52, 52, 5, DiveWater)
            .Block(new(11, 0, 11), new(13, 20, 53)).Block(new(51, 0, 11), new(53, 20, 53))
            .Block(new(11, 0, 11), new(53, 20, 13)).Block(new(11, 0, 51), new(53, 20, 53))
            .Block(new(30, 0, 30), new(34, 17.9f, 34));
        var roof = world.Mesh(new Vector3[] { new(12, 17, 12), new(52, 19, 12), new(52, 19, 52), new(12, 17, 52) },
            new[] { 0, 2, 1, 0, 3, 2 });
        world.Place(roof, Matrix4x4.Identity, origin: roofOrigin);
        var map = AirMapBuilder.Build(world.Build(), null, new[] { new Vector3(32, 17.7f, 32) }, out _, aetheryteSeeds: true);

        var cave = map.RegionAt(new(22, 12, 22));
        var lake = map.RegionAt(new(22, 2, 22));
        Assert.True(map.Joined(cave, lake, AirMode.Either), $"cave {cave}, lake {lake}");
        Assert.Equal(-1, map.RegionAt(new(22, 22, 22)));
    }

    [Fact]
    public void ACrystalWithNestedOpenEndedShellsCanSeedTheAirBesideIt()
    {
        var world = Ground();
        var corners = UnitShapes.Box.Vertices;
        var sides = UnitShapes.Box.Indices.Chunk(3)
            .Where(t => corners[t[0]].Y != corners[t[1]].Y || corners[t[0]].Y != corners[t[2]].Y)
            .SelectMany(t => t).ToArray();
        // Several game crystals put two or more enclosing rings in a single collision file.
        var vertices = new[] { 1f, 2f }.SelectMany(r => corners.Select(c => new Vector3(30 + r * c.X, 15 + 15 * c.Y, 30 + r * c.Z)));
        var rings = world.Mesh(vertices.ToArray(), sides.Concat(sides.Select(i => i + corners.Length)).ToArray());
        world.Place(rings, Matrix4x4.Identity);
        var map = AirMapBuilder.Build(world.Build(), null, new[] { new Vector3(30, 3, 30) }, out _, aetheryteSeeds: true);
        Assert.True(map.RegionAt(new(15, 6, 30)) >= 0);
    }

    [Fact]
    public void ACrystalWhoseMarkerSitsInsideItsOwnPlinthStillSeedsTheAirAroundIt()
    {
        // Sideways at the marker's own height every way runs into the rim; straight up from beside the marker crosses
        // the plinth's top.
        var map = AirMapBuilder.Build(PlinthCrystal(rimTop: 0.3f).Build(), null, new[] { new Vector3(30, 0, 30) }, out _, aetheryteSeeds: true);
        Assert.True(map.RegionAt(new(10, 5, 10)) >= 0);
    }

    [Fact]
    public void ARoofSheetJustOverAPlinthCrystalKeepsTheSkyOut()
    {
        // The crystal's own plinth may be risen through, the single-sided roof a yalm over the marker may not: under it
        // there is too little room to fly, so the sky over it is all that is near, and it can't be reached.
        var world = PlinthCrystal(rimTop: 0.3f);
        world.Place(world.Mesh(new Vector3[] { new(0, 1, 0), new(60, 1, 0), new(60, 1, 60), new(0, 1, 60) }, new[] { 0, 2, 1, 0, 3, 2 }), Matrix4x4.Identity);
        var failure = Assert.Throws<InvalidOperationException>(() =>
            AirMapBuilder.Build(world.Build(), null, new[] { new Vector3(30, 0, 30) }, out _, aetheryteSeeds: true));
        Assert.Contains(", 0 of them reached", failure.Message);
    }

    [Fact]
    public void ACeilingWithinTwoYalmsOfThePlinthIsNotRisenInto()
    {
        // The rim stands higher than a yalm, so only a rise of 1.5 or 2 clears it; a ceiling 1.2 yalms over the marker
        // shuts those rises, be it the underside of the crystal spread over its rim (its own collider is passed only on
        // the way out, never into) or a slab of its own. Without the ceiling the same crystal reaches the air beside it.
        var marker = new[] { new Vector3(30, 0, 30) };
        Assert.True(AirMapBuilder.Build(PlinthCrystal(rimTop: 1.3f).Build(), null, marker, out _, aetheryteSeeds: true).RegionAt(new(10, 5, 10)) >= 0);
        foreach (var world in new[] { PlinthCrystal(rimTop: 1.3f, bodyBottom: 1.2f, bodyHalf: 4), PlinthCrystal(rimTop: 1.3f).Block(new(20, 1.2f, 20), new(40, 2, 40)) })
        {
            var failure = Assert.Throws<InvalidOperationException>(() => AirMapBuilder.Build(world.Build(), null, marker, out _, aetheryteSeeds: true));
            Assert.Contains(", 0 of them reached", failure.Message);
        }
    }

    /// <summary>
    /// Ground a hair under a crystal whose marker is at (30, 0, 30), as Shaaloani's are made: one collider holds a plinth
    /// whose top lies 0.11 yalm over the marker, a raised rim from 3.3 to 4 yalms out, and the crystal floating over it
    /// (2 yalms wide, from 2.05 yalms up, unless told otherwise).
    /// </summary>
    private static ZoneScene.Builder PlinthCrystal(float rimTop, float bodyBottom = 2.05f, float bodyHalf = 1)
    {
        var world = Ground(-0.05f);
        var boxes = new (Vector3 Min, Vector3 Max)[]
        {
            (new(28, -0.5f, 28), new(32, 0.11f, 32)),
            (new(26, -0.5f, 26), new(34, rimTop, 26.7f)), (new(26, -0.5f, 33.3f), new(34, rimTop, 34)),
            (new(26, -0.5f, 26), new(26.7f, rimTop, 34)), (new(33.3f, -0.5f, 26), new(34, rimTop, 34)),
            (new(30 - bodyHalf, bodyBottom, 30 - bodyHalf), new(30 + bodyHalf, 12, 30 + bodyHalf)),
        };
        var corners = UnitShapes.Box.Vertices;
        var vertices = boxes.SelectMany(b => corners.Select(c => (b.Min + b.Max) / 2 + (b.Max - b.Min) / 2 * c)).ToArray();
        var indices = boxes.SelectMany((_, i) => UnitShapes.Box.Indices.Select(n => n + i * corners.Length)).ToArray();
        world.Place(world.Mesh(vertices, indices), Matrix4x4.Identity);
        return world;
    }

    [Fact]
    public void AnAetheryteInASealedPocketCannotOpenTheSkyAcrossItsWalls()
    {
        var scene = Room(Ground(), new(20, 0, 20), new(40, 12, 40)).Build();
        Assert.Throws<InvalidOperationException>(() =>
            AirMapBuilder.Build(scene, null, new[] { new Vector3(30, 6, 30) }, out _, aetheryteSeeds: true));
    }

    [Fact]
    public void AGapNarrowerThanThreeColumnsIsFlownThroughBySmallOnesOnly()
    {
        // Two long high walls with five yalms between them: too narrow for columns of two yalms, wide enough for columns of one.
        ZoneScene Slot() => new ZoneScene.Builder().Floor(-60, -300, 120, 360, 0)
            .Block(new Vector3(26, 0, -300), new Vector3(34, 80, 27.5f))
            .Block(new Vector3(26, 0, 32.5f), new Vector3(34, 80, 360))
            .Build();
        Vector3 from = new(10, 3, 30), to = new(50, 3, 30);
        var scene = Slot();

        var coarse = AirMapBuilder.Build(scene, new AirSettings { Fine = 0 });
        var over = coarse.Find(from, to);
        Sound(scene, coarse, over, from, to);
        Assert.True(over.Points.Max(p => p.Position.Y) > 80);

        foreach (var settings in new[] { new AirSettings(), new AirSettings { Cell = 1, Fine = 0 } })
        {
            var map = AirMapBuilder.Build(scene, settings);
            var through = map.Find(from, to);
            Sound(scene, map, through, from, to);
            Assert.True(through.Points.All(p => p.Position.Y < 80));
        }
    }

    [Fact]
    public void ALineIsFreeWhicheverEndIsNamedFirst()
    {
        var scene = World(9);
        var map = AirMapBuilder.Build(scene);
        var free = 0;
        foreach (var (from, to) in Requests(map, 9, 200))
        {
            Assert.Equal(map.Clear(from, to), map.Clear(to, from));
            if (map.Clear(from, to)) free++;
        }
        Assert.InRange(free, 10, 190);
    }

    [Fact]
    public void BetweenTwoClosedBlocksInEmptyVoidThereIsAPath()
    {
        var scene = new ZoneScene.Builder()
            .Block(new Vector3(0, 0, 0), new Vector3(20, 10, 20))
            .Block(new Vector3(60, 0, 0), new Vector3(80, 10, 20))
            .Build();
        var map = AirMapBuilder.Build(scene);

        // From on top of one to on top of the other, and from underneath one to on top of the other.
        Vector3 onFirst = new(10, 13, 10), onSecond = new(70, 13, 10), underFirst = new(10, -6, 10);
        Sound(scene, map, map.Find(onFirst, onSecond), onFirst, onSecond);
        var round = map.Find(underFirst, onSecond);
        Sound(scene, map, round, underFirst, onSecond);
        Assert.True(round.Points.Count > 2);
        // Inside a block nothing is free.
        Assert.Equal(-1, map.RegionAt(new Vector3(10, 5, 10)));
    }

    /// <summary>A sea eleven yalms deep over a flat bed, with a rock in it that reaches out of the water.</summary>
    private static ZoneScene Sea()
        => Ground()
            .Floor(0, 0, 60, 60, 11, DiveWater)
            .Block(new Vector3(26, 0, 10), new Vector3(34, 20, 50))
            .Build();

    [Fact]
    public void FlyingStaysAboveWater()
    {
        var scene = Sea();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(10, 14, 30), to = new(50, 14, 30);
        var path = map.Find(from, to, AirMode.Fly);

        Sound(scene, map, path, from, to);
        Assert.All(path.Points, p => Assert.True(p.Medium == AirMedium.Air && p.Position.Y >= 12.5f - 0.001f));
        Assert.Equal(AirReason.GoalNotFree, map.Find(from, new Vector3(50, 5, 30), AirMode.Fly).Reason);
        Assert.Equal(AirReason.StartNotFree, map.Find(new Vector3(10, 5, 30), to, AirMode.Fly).Reason);
    }

    [Fact]
    public void DivingStaysBelowWater()
    {
        var scene = Sea();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(10, 5, 30), to = new(50, 5, 30);
        var path = map.Find(from, to, AirMode.Dive);

        Sound(scene, map, path, from, to);
        Assert.True(path.Points.Count > 2);
        Assert.All(path.Points, p => Assert.True(p.Medium == AirMedium.Water && p.Position.Y <= 9.5f + 0.001f));
        Assert.Equal(AirReason.GoalNotFree, map.Find(from, new Vector3(50, 14, 30), AirMode.Dive).Reason);
    }

    [Fact]
    public void TheSeaUnderAShelfOfRockIsWater()
    {
        // Thirty yalms deep, with a slab of rock right across it whose underside is ten yalms over the bed.
        var scene = Ground()
            .Floor(0, 0, 60, 60, 30, DiveWater)
            .Block(new Vector3(20, 10, -5), new Vector3(40, 34, 65))
            .Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(8, 5, 30), to = new(52, 5, 30), under = new(30, 5, 30);

        Assert.True(map.RegionAt(from) >= 0);
        Assert.Equal(map.RegionAt(from), map.RegionAt(under));
        var path = map.Find(from, to, AirMode.Dive);
        Sound(scene, map, path, from, to);
        Assert.All(path.Points, p => Assert.Equal(AirMedium.Water, p.Medium));
        Assert.Equal(AirReason.GoalNotFree, map.Find(new Vector3(8, 40, 30), under, AirMode.Fly).Reason);
    }

    [Fact]
    public void BesideALidJustUnderTheSurfaceTheWaterIsWaterButNotUnderIt()
    {
        // The lid's underside is five yalms under the surface: whether one can swim under such a thing isn't known.
        var scene = Ground()
            .Floor(0, 0, 60, 60, 30, DiveWater)
            .Block(new Vector3(20, 25, -5), new Vector3(40, 34, 65))
            .Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 open = new(8, 5, 30), beside = new(19, 5, 30), under = new(30, 5, 30);

        Assert.Equal(map.RegionAt(open), map.RegionAt(beside));
        Assert.NotEqual(map.RegionAt(open), map.RegionAt(under));
        Assert.True(map.Find(open, beside, AirMode.Dive).Reason == AirReason.None);
        Assert.Equal(AirReason.GoalNotFree, map.Find(open, under, AirMode.Dive).Reason);
    }

    private const ulong Plain = 0x7001;
    private const ulong SwitchedOn = Surfaces.Switched | Plain;
    private static readonly Vector3 LakeStart = new(4, 46, 4), LakeBed = new(30, 2, 30);

    /// <summary>A lake forty yalms deep between banks that stand four yalms out of it, with one more collider in it.</summary>
    private static ZoneScene.Builder Lake(Vector3 min, Vector3 max, ulong material, ColliderOrigin origin = ColliderOrigin.Invisible,
        ColliderOrigin water = ColliderOrigin.Terrain, float depth = 40)
    {
        var world = Ground()
            .Block(new(-5, -50, -5), new(0, 44, 65)).Block(new(60, -50, -5), new(65, 44, 65))
            .Block(new(-5, -50, -5), new(65, 44, 0)).Block(new(-5, -50, 60), new(65, 44, 65));
        world.Place(world.Mesh(UnitShapes.Box), Matrix4x4.CreateScale((max - min) / 2) * Matrix4x4.CreateTranslation((min + max) / 2),
            7, material, ulong.MaxValue, origin);
        return world.Place(world.Mesh([new(0, depth, 0), new(60, depth, 0), new(60, depth, 60), new(0, depth, 60)], [0, 2, 1, 0, 3, 2], DiveWater),
            Matrix4x4.Identity, origin: water);
    }

    [Theory]
    [InlineData(SwitchedOn, 39f, 39.4f)] // just under the surface
    [InlineData(SwitchedOn, 39f, 40f)] // level with it
    [InlineData(SwitchedOn, 19.4f, 39.4f)] // as deep as half the lake
    [InlineData(SwitchedOn, 20f, 21f)] // half way down
    [InlineData(Plain, 39f, 39.4f)] // not switched, but a lid over the whole lake
    [InlineData(Plain, 19.4f, 39.4f)]
    public void AnUnseenLidUnderTheWaterDoesNotKeepADiverFromTheBed(ulong material, float low, float high)
    {
        // Yak T'el and the Ruby Sea (reports of 18 and 23 December 2026): every gathering point on the lake bed was out of reach.
        var scene = Lake(new(-5, low, -5), new(65, high, 65), material).Build();
        var map = AirMapBuilder.Build(scene);

        var path = map.Find(LakeStart, LakeBed, AirMode.Either);
        Assert.True(path.Complete, $"no route: {path.Reason}");
        Assert.Equal(AirMedium.Water, path.Points[^1].Medium);
        Assert.Equal(AirReason.GoalNotFree, map.Find(LakeStart, LakeBed, AirMode.Fly).Reason);
    }

    [Theory]
    [InlineData(SwitchedOn, ColliderOrigin.Invisible, 30f, 44f)] // rises out of the water
    [InlineData(SwitchedOn, ColliderOrigin.Part, 39f, 39.4f)] // a thing one can see
    [InlineData(SwitchedOn, ColliderOrigin.Live, 39f, 39.4f)]
    [InlineData(Surfaces.Switched | Surfaces.KindZoneWall, ColliderOrigin.Invisible, 39f, 39.4f)]
    [InlineData(Plain, ColliderOrigin.Invisible, 20f, 21f)] // never switched, and no lid at the surface
    public void WhatElseLiesAcrossALakeStillBarsTheWayToItsBed(ulong material, ColliderOrigin origin, float low, float high)
        => Assert.False(AirMapBuilder.Build(Lake(new(-5, low, -5), new(65, high, 65), material, origin).Build())
            .Find(LakeStart, LakeBed, AirMode.Either).Complete);

    [Fact]
    public void AnUnseenGateUnderWaterStillBarsTheWay()
    {
        // From side to side and thirty yalms up from the bed, two yalms thick: a dive has to go over it.
        var map = AirMapBuilder.Build(Lake(new(-5, 0, 29), new(65, 30, 31), SwitchedOn).Build());
        Vector3 from = new(30, 5, 10), to = new(30, 5, 50);

        Assert.False(map.Clear(from, to));
        var path = map.Find(from, to, AirMode.Dive);
        Assert.True(path.Complete);
        Assert.Contains(path.Points, p => p.Position.Y > 31);
    }

    [Fact]
    public void AnUnseenGateLeaningOverUnderWaterStillBarsTheWay()
    {
        // A sheet standing upright and turned an eighth about its own middle: long both ways, and no lid.
        var world = Lake(new(0, 0, 0), new(1, 1, 1), Surfaces.WalkersOnly);
        world.Place(world.Mesh(UnitShapes.Box), Matrix4x4.CreateScale(14, 14, 1) * Matrix4x4.CreateRotationZ(MathF.PI / 4)
            * Matrix4x4.CreateTranslation(30, 20, 30), 8, SwitchedOn, ulong.MaxValue, ColliderOrigin.Invisible);
        Assert.False(AirMapBuilder.Build(world.Build()).Clear(new(30, 20, 10), new(30, 20, 50)));
    }

    [Fact]
    public void AnUnseenFenceRoundAPlaceUnderWaterStillBarsTheWay()
    {
        // Four walls in one mesh: wide by its bounds, and no lid.
        var fence = new ZoneScene.Builder().Block(new(15, 0, 15), new(45, 30, 17)).Block(new(15, 0, 43), new(45, 30, 45))
            .Block(new(15, 0, 15), new(17, 30, 45)).Block(new(43, 0, 15), new(45, 30, 45)).Build();
        var vertices = fence.Meshes.SelectMany(m => m.Vertices).ToArray();
        var indices = fence.Meshes.SelectMany((m, i) => m.Indices.Select(v => v + 8 * i)).ToArray();
        var world = Lake(new(0, 0, 0), new(1, 1, 1), Surfaces.WalkersOnly);
        world.Place(world.Mesh(vertices, indices, SwitchedOn), Matrix4x4.Identity, 8, origin: ColliderOrigin.Invisible);
        Assert.False(AirMapBuilder.Build(world.Build()).Clear(new(30, 10, 30), new(30, 10, 52)));
    }

    [Fact]
    public void AWatersTopThatIsAnUnseenColliderItselfCounts()
    {
        var world = Lake(new(-5, 39, -5), new(65, 39.4f, 65), SwitchedOn, water: ColliderOrigin.Invisible);
        Assert.True(AirMapBuilder.Build(world.Build()).Find(LakeStart, LakeBed, AirMode.Either).Complete);
    }

    [Fact]
    public void AnUnseenLidUnderTheLakeBedIsNoneOfTheWaters()
    {
        // A cave under the bed, shut half way up by a switched collider: the water lies over the bed, not over the collider.
        var world = Lake(new(-5, -20, -5), new(65, -19, 65), SwitchedOn).Floor(0, 0, 60, 60, -40);
        var map = AirMapBuilder.Build(world.Block(new(0, -1, 0), new(60, 0, 60)).Build());

        Assert.True(map.RegionAt(new(30, -10, 30)) >= 0);
        Assert.False(map.Clear(new(30, -10, 30), new(30, -30, 30)));
    }

    [Theory]
    [InlineData(false, false, 40f)]
    [InlineData(true, false, 40f)]
    [InlineData(false, true, 40f)]
    [InlineData(true, true, 40f)]
    [InlineData(false, false, 10f)] // so shallow that the air over the lake is near the point too
    [InlineData(false, true, 10f)]
    public async Task ATripDivesToAGatheringPointOnABedUnderAnUnseenLid(bool diving, bool betweenRocks, float depth)
    {
        var world = Lake(new(-5, depth - 1, -5), new(65, depth - 0.6f, 65), SwitchedOn, depth: depth);
        // Rocks close round the point: the map's free water ends over them, further up than the point can be opened from.
        if (betweenRocks) world.Block(new(20, 0, 20), new(28, 3, 40)).Block(new(32, 0, 20), new(40, 3, 40));
        var scene = world.Build();
        var map = AirMapBuilder.Build(scene);
        using var ground = new GroundMap(GroundSettings.Game);
        var builder = new GroundTileBuilder(ground.Settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, ground.Settings))
            ground.Add(builder.Build(scene, tile));
        var maps = new LoadedTripMaps(ground, map, ZoneFixes.Empty);
        var node = new Vector3(30, 0.4f, 30);
        var request = new TripRequest(diving ? new(10, 5, 10) : new(10, 45, 10), node, 1.8f,
            MayFly: true, MayMount: true, Mounted: true, Flying: !diving, Diving: diving) { VariedEnd = true, EndRange = 2.8f };
        var trip = await TripPlanner.Plan(maps, request, CancellationToken.None);

        Assert.Null(trip.Failure);
        var leg = Assert.Single(trip.Legs);
        Assert.False(leg.Land);
        Assert.InRange(Vector3.Distance(leg.Points[^1], node) + Trip.EndArrive, 0, 2.8f);
        if (betweenRocks) Assert.InRange(Vector3.Distance(leg.Points[^2], node), 2.8f, 6f);
    }

    [Fact]
    public void ADryCaveUnderTheSeaBedStaysAir()
    {
        var scene = Room(Ground(-30).Floor(0, 0, 60, 60, 30, DiveWater), new Vector3(20, -29, 20), new Vector3(40, -10, 40))
            .Floor(0, 0, 60, 60, 0).Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 sea = new(8, 10, 30), cave = new(30, -20, 30);

        Assert.True(map.RegionAt(cave) >= 0);
        Assert.NotEqual(map.RegionAt(sea), map.RegionAt(cave));
        Assert.Equal(AirReason.GoalNotFree, map.Find(sea, cave, AirMode.Dive).Reason);
        Assert.Equal(AirReason.None, map.Find(cave + 3 * Vector3.UnitX, cave - 3 * Vector3.UnitX, AirMode.Fly).Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATripFromAnAlreadyOccupiedSmallWaterRegionCanStayBelowOrSurface(bool surface)
    {
        var scene = Ground().Floor(8, 8, 24, 24, 11, DiveWater).Build();
        var map = AirMapBuilder.Build(scene, new AirSettings { SnapRegion = int.MaxValue });
        Vector3 from = new(12, 4, 12), to = new(20, surface ? 15 : 5, 20);
        Assert.True(map.RegionAt(from) >= 0);
        Assert.False(map.Snap(from, AirMode.Either, out _));

        using var ground = new GroundMap(GroundSettings.Game);
        var maps = new LoadedTripMaps(ground, map, ZoneFixes.Empty);
        var request = new TripRequest(from, to, 1.5f, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: true);
        var trip = await TripPlanner.Plan(maps, request, CancellationToken.None);
        Assert.Null(trip.Failure);
        var leg = Assert.Single(trip.Legs);
        Assert.Equal(AirMode.Either, leg.Mode);
        Assert.Equal(from, leg.Points[0]);
        Assert.InRange(Vector3.Distance(leg.Points[^1], to), 0, request.Range);
        Assert.Equal(surface ? AirMedium.Air : AirMedium.Water, map.Regions[map.RegionAt(leg.Points[^1])].Medium);
        Assert.False(leg.Land);
    }

    [Fact]
    public async Task ASpearfishingApproachSwimsToTheNodeWithoutRemountingOrFlying()
    {
        var map = AirMapBuilder.Build(Ground().Floor(8, 8, 24, 24, 11, DiveWater).Build());
        using var ground = new GroundMap(GroundSettings.Game);
        var maps = new LoadedTripMaps(ground, map, ZoneFixes.Empty);
        var request = new TripRequest(new(12, 8, 12), new(12, 3, 12), 1.5f,
            MayFly: true, MayMount: false, Mounted: false, Flying: false, Diving: true);
        var trip = await TripPlanner.Plan(maps, request, CancellationToken.None);
        Assert.Null(trip.Failure);
        Assert.False(trip.MountFirst);
        Assert.Equal(0.0, trip.Estimate![TripTimeKind.Mount]);
        Assert.Equal(0f, trip.Risk.Mounted);
        var leg = Assert.Single(trip.Legs);
        Assert.Equal(AirMode.Dive, leg.Mode);
        Assert.False(leg.Land);
        Assert.InRange(Vector3.Distance(leg.Points[^1], request.To), 0, request.Range);

        var above = await TripPlanner.Plan(maps, request with { To = new(12, 15, 12) }, CancellationToken.None);
        Assert.NotNull(above.Failure);
    }

    [Fact]
    public async Task AFreeSwimmerCanSurfaceAndWalkToAJoinedStand()
    {
        var scene = Ground().Floor(8, 8, 24, 24, 11, DiveWater).Floor(24, 8, 40, 24, 11).Build();
        var map = AirMapBuilder.Build(scene);
        using var ground = new GroundMap(GroundSettings.Game);
        var builder = new GroundTileBuilder(ground.Settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, ground.Settings))
            ground.Add(builder.Build(scene, tile));
        var maps = new LoadedTripMaps(ground, map, ZoneFixes.Empty);
        var request = new TripRequest(new(12, 4, 12), new(32, 11, 12), 1.5f,
            MayFly: true, MayMount: false, Mounted: false, Flying: false, Diving: true);
        var trip = await TripPlanner.Plan(maps, request, CancellationToken.None);
        Assert.Null(trip.Failure);
        Assert.False(trip.MountFirst);
        Assert.Equal(2, trip.Legs.Count);
        Assert.True(trip.Legs[0].Surface);
        Assert.Equal(AirMode.Dive, trip.Legs[0].Mode);
        Assert.Equal(LegKind.Walk, trip.Legs[1].Kind);
        Assert.InRange(Vector3.Distance(trip.Legs[1].Points[^1], request.To), 0, request.Range);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATripCanEndOnTheMappedWaterSurface(bool mounted)
    {
        var scene = Ground().Floor(8, 8, 24, 24, 11, DiveWater).Build();
        var map = AirMapBuilder.Build(scene);
        using var ground = new GroundMap(GroundSettings.Game);
        var builder = new GroundTileBuilder(ground.Settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, ground.Settings))
            ground.Add(builder.Build(scene, tile));
        var maps = new LoadedTripMaps(ground, map, ZoneFixes.Empty);
        var request = new TripRequest(new(12, 4, 12), new(18, 11, 12), 1.5f,
            MayFly: true, MayMount: mounted, Mounted: mounted, Flying: false, Diving: true);
        var trip = await TripPlanner.Plan(maps, request, CancellationToken.None);
        Assert.Null(trip.Failure);
        Assert.False(trip.MountFirst);
        var leg = Assert.Single(trip.Legs);
        Assert.Equal(mounted, leg.Land);
        Assert.Equal(!mounted, leg.Surface);
        Assert.InRange(Vector3.Distance(leg.Points[^1], request.To), 0, request.Range);
    }

    [Fact]
    public void FlyingOrDivingCrossesTheWatersTopOnce()
    {
        var scene = Sea();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(10, 5, 30), to = new(50, 14, 30);
        var path = map.Find(from, to, AirMode.Either);

        Sound(scene, map, path, from, to);
        Assert.Equal(AirMedium.Water, path.Points[0].Medium);
        Assert.Equal(AirMedium.Air, path.Points[^1].Medium);
        var changes = 0;
        for (var i = 1; i < path.Points.Count; i++)
        {
            if (path.Points[i - 1].Medium == path.Points[i].Medium) continue;
            changes++;
            // The leg through the surface goes straight up.
            Assert.Equal(path.Points[i - 1].Position.X, path.Points[i].Position.X);
            Assert.Equal(path.Points[i - 1].Position.Z, path.Points[i].Position.Z);
        }
        Assert.Equal(1, changes);

        // Air and water are regions of their own, joined only for a path that may do both.
        int air = map.RegionAt(to), sea = map.RegionAt(from);
        Assert.NotEqual(air, sea);
        Assert.False(map.Joined(air, sea, AirMode.Fly));
        Assert.True(map.Joined(air, sea, AirMode.Either));
    }

    [Fact]
    public void TheSameRequestGivesTheSamePath()
    {
        var scene = World(7);
        var first = AirMapBuilder.Build(scene);
        var second = AirMapBuilder.Build(scene);
        foreach (var (from, to) in Requests(first, 7, 12))
        {
            var a = first.Find(from, to);
            var b = first.Find(from, to);
            var c = second.Find(from, to);
            Assert.Equal(a.End, b.End);
            Assert.Equal(a.Points, b.Points);
            Assert.Equal(a.Length, b.Length);
            Assert.Equal(a.Points, c.Points);
        }
    }

    /// <summary>A floor with blocks of all sizes on it and above it, the same for the same seed.</summary>
    private static ZoneScene World(int seed)
    {
        var random = new Random(seed);
        var world = Ground(size: 80);
        for (var i = 0; i < 14; i++)
        {
            float x = random.Next(0, 70), z = random.Next(0, 70), y = random.Next(0, 3) == 0 ? random.Next(4, 20) : 0;
            float w = random.Next(2, 20), d = random.Next(2, 20), h = random.Next(2, 30);
            world.Block(new Vector3(x, y, z), new Vector3(x + w, y + h, z + d));
        }
        return world.Build();
    }

    /// <summary>Pairs of free points over a world, the same for the same seed.</summary>
    private static List<(Vector3 From, Vector3 To)> Requests(AirMap map, int seed, int count)
    {
        var random = new Random(seed * 31 + 1);
        var points = new List<Vector3>();
        for (var tries = 0; points.Count < count * 2 && tries < 10_000; tries++)
        {
            var wish = new Vector3(random.NextSingle() * 90 - 5, random.NextSingle() * 40 - 2, random.NextSingle() * 90 - 5);
            if (map.Snap(wish, AirMode.Fly, out var free)) points.Add(free);
        }
        var pairs = new List<(Vector3, Vector3)>();
        for (var i = 0; i + 1 < points.Count; i += 2) pairs.Add((points[i], points[i + 1]));
        return pairs;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void InRandomWorldsEveryPathHoldsAgainstTheTriangles(int seed)
    {
        var scene = World(seed);
        var map = AirMapBuilder.Build(scene);
        var proof = new AirProof(scene);
        var complete = 0;
        foreach (var (from, to) in Requests(map, seed, 60))
        {
            Assert.True(proof.Clearance(from) >= NearEnds, $"snapped to {from}, {proof.Clearance(from)} from something solid");
            var path = map.Find(from, to);
            if (!path.Complete)
            {
                // Without a route only for the one honest reason, and the regions agree.
                Assert.Equal(AirReason.DifferentRegions, path.Reason);
                Assert.NotEqual(map.RegionAt(from), map.RegionAt(to));
                continue;
            }
            complete++;
            Assert.Equal(map.RegionAt(from), map.RegionAt(to));
            Sound(scene, map, path, from, to);
            Assert.True(path.Length >= Vector3.Distance(from, to) - 0.01f);
        }
        Assert.True(complete >= 40, $"only {complete} paths found");
    }

    [Fact]
    public void AMapReadBackAnswersAsTheOneWritten()
    {
        var scene = new ZoneScene.Builder()
            .Floor(0, 0, 80, 80, 0)
            .Floor(0, 0, 80, 80, 11, DiveWater)
            .Block(new Vector3(26, 0, 10), new Vector3(34, 20, 50))
            .Block(new Vector3(50, 16, 50), new Vector3(70, 22, 70))
            .Build();
        var map = AirMapBuilder.Build(scene, new AirSettings { Margin = 1.25f, SnapReach = 20 });
        using var stream = new MemoryStream();
        map.Save(stream);
        stream.Position = 0;
        var back = AirMap.Load(stream);

        Assert.Equal(map.Settings, back.Settings);
        Assert.Equal(map.Bounds, back.Bounds);
        Assert.Equal(map.PlaceCount, back.PlaceCount);
        Assert.Equal(map.Regions, back.Regions);
        var (columnsX, columnsZ) = map.Size;
        List<AirInterval> a = new(), b = new();
        for (var z = 0; z < columnsZ; z++)
            for (var x = 0; x < columnsX; x++)
            {
                map.Column(x, z, a);
                back.Column(x, z, b);
                Assert.Equal(a, b);
            }

        var random = new Random(5);
        for (var i = 0; i < 40; i++)
        {
            var mode = (AirMode)(i % 3);
            Vector3 p = new(random.NextSingle() * 80, random.NextSingle() * 30, random.NextSingle() * 80), q = new(random.NextSingle() * 80, random.NextSingle() * 30, random.NextSingle() * 80);
            Assert.Equal(map.Snap(p, mode, out var from), back.Snap(p, mode, out var from2));
            Assert.Equal(map.Snap(q, mode, out var to), back.Snap(q, mode, out var to2));
            Assert.Equal(from, from2);
            Assert.Equal(to, to2);
            AirPath one = map.Find(from, to, mode), two = back.Find(from, to, mode);
            Assert.Equal(one.End, two.End);
            Assert.Equal(one.Reason, two.Reason);
            Assert.Equal(one.Points, two.Points);
        }

        // Something that is not a map is refused, not misread.
        Assert.Throws<InvalidDataException>(() => AirMap.Load(new MemoryStream(new byte[64])));
    }

    [Fact]
    public void AZonesLidAndWallBarTheWayButDoNotMakeTheZoneUnderGround()
    {
        // A lid that faces up, as a single sheet: by the facing rule alone everything under it would be "under the ground".
        var world = Ground();
        world.Place(world.Mesh(
                new[] { new Vector3(-20, 40, -20), new Vector3(80, 40, -20), new Vector3(80, 40, 80), new Vector3(-20, 40, 80) },
                new[] { 0, 2, 1, 0, 3, 2 }, ZoneWall), Matrix4x4.Identity, origin: ColliderOrigin.Invisible);
        var scene = world.Build();
        var map = AirMapBuilder.Build(scene);

        Vector3 below = new(30, 20, 30), above = new(30, 50, 30);
        Assert.True(map.RegionAt(below) >= 0);
        Assert.True(map.RegionAt(new Vector3(30, 38.4f, 30)) >= 0);
        Assert.Equal(-1, map.RegionAt(new Vector3(30, 39, 30)));
        Assert.True(map.RegionAt(above) >= 0);
        // The lid ends at the world's edge, so there is a way round it, and it is taken rather than the lid crossed.
        var path = map.Find(below, above);
        Sound(scene, map, path, below, above);
        Assert.True(path.Length > 60);
    }

    [Fact]
    public void ASheetUnderTheGroundDoesNotOpenTheInsideOfTheGround()
    {
        // A zone's bottom sheet lying under the ground: between the two there is no floor, only the ground's back.
        var world = Ground(y: 12);
        world.Place(world.Mesh(
                new[] { new Vector3(-30, 0, -30), new Vector3(90, 0, -30), new Vector3(90, 0, 90), new Vector3(-30, 0, 90) },
                new[] { 0, 2, 1, 0, 3, 2 }, ZoneWall), Matrix4x4.Identity, origin: ColliderOrigin.Invisible);
        var map = AirMapBuilder.Build(world.Build());

        Assert.Equal(-1, map.RegionAt(new Vector3(30, 6, 30)));
        Assert.Equal(-1, map.RegionAt(new Vector3(30, -8, 30)));
        Assert.True(map.RegionAt(new Vector3(30, 18, 30)) >= 0);
        // Beside the ground the sheet has the open sky over it, and under it the open void.
        Assert.True(map.RegionAt(new Vector3(-15, 6, 30)) >= 0);
        Assert.True(map.RegionAt(new Vector3(-15, -8, 30)) >= 0);
    }

    [Fact]
    public void ASurfaceOnlyWalkersAreStoppedByIsFlownThrough()
    {
        var world = Ground();
        world.Block(new Vector3(28, 0, -100), new Vector3(32, 80, 160), Surfaces.WalkersOnly);
        var scene = world.Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(10, 3, 30), to = new(50, 3, 30);
        Assert.True(map.Clear(from, to));
        Assert.Equal(2, map.Find(from, to).Points.Count);
    }

    [Fact]
    public void ASlabThatOnlyMarksWhereToFishIsFlownThrough()
    {
        // As the sea of clouds has them: a wide slab with the fishing bit and nothing that says whom it stops.
        var world = Ground();
        world.Block(new Vector3(28, 0, -100), new Vector3(32, 80, 160), Surfaces.Fishing);
        var map = AirMapBuilder.Build(world.Build());
        Assert.True(map.Clear(new Vector3(10, 3, 30), new Vector3(50, 3, 30)));
        Assert.True(Surfaces.IsFishingMark(Surfaces.Fishing));
        // Water one fishes in is water, and a fishing surface that stops characters is solid.
        Assert.False(Surfaces.IsFishingMark(DiveWater));
        Assert.False(Surfaces.IsFishingMark(Surfaces.Fishing | 0x2000UL));
        Assert.Equal(AirSolid.Solid, AirMapBuilder.Kind(Surfaces.Fishing | 0x2000UL, ColliderOrigin.Part));
        Assert.Equal(AirSolid.Water, AirMapBuilder.Kind(DiveWater, ColliderOrigin.Terrain));
        Assert.Equal(AirSolid.Solid, AirMapBuilder.Kind(Surfaces.Water, ColliderOrigin.Terrain)); // water one can't dive into holds a flyer too
        Assert.Equal(AirSolid.Solid, AirMapBuilder.Kind(0, ColliderOrigin.Part));
    }

    [Fact]
    public void ASearchThatRunsOutSaysSoAndGivesNoPartOfAPath()
    {
        var scene = Tunnel(2.5f);
        var map = AirMapBuilder.Build(scene, new AirSettings { SearchLimit = 5 });
        var path = map.Find(new Vector3(10, 3, 12), new Vector3(50, 3, 48));
        Assert.Equal(AirEnd.NoRoute, path.End);
        Assert.Equal(AirReason.SearchLimit, path.Reason);
        Assert.Empty(path.Points);
        Assert.Equal(5, path.Settled);
    }

    [Fact]
    public void TheProofCatchesAPathThroughAWallAndUnderTheGround()
    {
        var scene = Ground().Block(new Vector3(28, 0, 10), new Vector3(32, 20, 50)).Build();
        var proof = new AirProof(scene);

        var through = proof.Check(new[] { new Vector3(10, 3, 30), new Vector3(50, 3, 30) });
        Assert.True(through.Crossings > 0);
        var close = proof.Check(new[] { new Vector3(10, 3, 30), new Vector3(27.5f, 3, 30) });
        Assert.Equal(0, close.Crossings);
        Assert.Equal(0.5f, close.Clearance, 3);
        // The ends may be right beside something when the caller says so.
        Assert.True(proof.Check(new[] { new Vector3(10, 3, 30), new Vector3(27.5f, 3, 30) }, endSlack: 4).Clearance >= 3 - 0.001f);

        var under = proof.Check(new[] { new Vector3(10, -3, 30), new Vector3(20, -3, 30) });
        Assert.True(under.UnderGround > 0);
        Assert.Equal(0, proof.Check(new[] { new Vector3(10, 3, 30), new Vector3(20, 3, 30) }).UnderGround);
    }
}
