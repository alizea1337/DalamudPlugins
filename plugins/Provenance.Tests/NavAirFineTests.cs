using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Xunit;

namespace Provenance.Tests;

/// <summary>The flight map's small columns: what a mount can use beside something solid where a whole column of the map is shut.</summary>
public class NavAirFineTests
{
    private const ulong DiveWater = Surfaces.Water | Surfaces.Switched;
    private static readonly AirSettings MapAlone = new() { Fine = 0 };

    private static List<Vector3> Corners(AirPath path) => path.Points.Select(p => p.Position).ToList();

    private static void Sound(ZoneScene scene, AirPath path, float clearance = 0.45f)
    {
        Assert.True(path.Complete, $"no route: {path.Reason}");
        var proof = new AirProof(scene).Check(Corners(path));
        Assert.Equal((0, 0), (proof.Crossings, proof.UnderGround));
        Assert.True(proof.Clearance >= clearance, $"comes within {proof.Clearance} of something solid at {proof.Worst}");
    }

    [Fact]
    public void BesideATrunkTheAirRightOverTheSpotIsFree()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 60, 60, 0).Block(new(30, 0, 30), new(31, 12, 31)).Build();
        var spot = new Vector3(32.5f, 1.5f, 30.5f);

        Assert.True(AirMapBuilder.Build(scene, MapAlone).Snap(spot, AirMode.Fly, out var far));
        Assert.True(AirMapBuilder.Build(scene).Snap(spot, AirMode.Fly, out var near));

        Assert.True(Vector3.Distance(far, spot) > 1, "today's map has nothing free so near a trunk");
        Assert.Equal(spot, near);
    }

    [Fact]
    public void AStepBesideTheSpotIsTakenOnlyRightBesideIt()
    {
        // A wall two yalms thick: the air free on its far side is no air over a spot on this one.
        var scene = new ZoneScene.Builder().Floor(0, 0, 60, 60, 0).Block(new(20, 0, 30), new(40, 40, 32)).Block(new(20, 0, 26), new(40, 40, 28)).Build();
        var map = AirMapBuilder.Build(scene);
        Assert.True(map.RegionAt(new(30.5f, 5, 33.5f)) >= 0);
        Assert.True(!map.Snap(new Vector3(30.5f, 5, 29), AirMode.Fly, out var free) || free.Z < 25 || free.Z > 34 || free.X < 19 || free.X > 41, $"snapped to {free}");
    }

    [Fact]
    public void TheAirUnderAPlankIsNotTheAirOverASpotOnIt()
    {
        // A plank out of a tower with a roof over most of it: the nearest free air is a step off its end, below it.
        var scene = new ZoneScene.Builder().Floor(-60, -60, 60, 60, 0).Block(new(-6, 0, -4), new(6, 30, 4))
            .Floor(6, -1.5f, 8, 1.5f, 20).Block(new(-6, 23, -4), new(7.5f, 30, 4)).Build();

        Assert.True(AirMapBuilder.Build(scene).Snap(new Vector3(7, 21, 0), AirMode.Fly, out var free));

        Assert.True(free.Y >= 20, $"snapped to {free}");
    }

    [Fact]
    public void TheAirOverAnAwningIsNotTheAirOverASpotUnderIt()
    {
        // An awning a character stands under, too narrow for a whole column of the map to be free over it.
        var scene = new ZoneScene.Builder().Floor(0, 0, 60, 60, 0).Block(new(28, 0, 20), new(29, 40, 40))
            .Block(new(29, 2.6f, 20), new(32, 2.8f, 40)).Build();

        Assert.True(AirMapBuilder.Build(scene).Snap(new Vector3(30.5f, 1, 30), AirMode.Fly, out var free));

        Assert.True(free.X > 32, $"snapped to {free}, over the awning");
    }

    [Fact]
    public void ALongWayKeepsTheWiderDistanceFarFromItsEnds()
    {
        // Two high walls right across the way, a gap of five yalms in line with it and one of twenty further off, far from both ends.
        var scene = new ZoneScene.Builder().Floor(-200, -60, 200, 60, 0)
            .Block(new(-4, 0, -60), new(4, 80, -2.5f)).Block(new(-4, 0, 2.5f), new(4, 80, 20)).Block(new(-4, 0, 40), new(4, 80, 60)).Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 from = new(-150, 3, 0), to = new(150, 3, 0);

        var path = map.Find(from, to);

        Sound(scene, path, 1.45f);
        Assert.True(map.Clear(from, to), "the narrow gap is free all the same");
    }

    /// <summary>A hall with a gate five yalms wide and <paramref name="height"/> high as its only way out, 100 yalms deep.</summary>
    private static ZoneScene Hall(float height) => new ZoneScene.Builder().Floor(-60, -60, 60, 260, 0)
        .Block(new(-22, 0, 0), new(-20, 30, 100)).Block(new(20, 0, 0), new(22, 30, 100)).Block(new(-22, 0, 98), new(22, 30, 100))
        .Block(new(-22, 0, 0), new(-2.5f, 30, 2)).Block(new(2.5f, 0, 0), new(22, 30, 2)).Block(new(-2.5f, height, 0), new(2.5f, 30, 2))
        .Block(new(-22, 28, 0), new(22, 30, 100)).Build();

    [Fact]
    public void AGateOnlySmallColumnsOpenJoinsWhatLiesBehindIt()
    {
        var scene = Hall(8);
        Vector3 deep = new(10, 5, 80), outside = new(0, 5, -40);

        Assert.Equal(AirReason.DifferentRegions, AirMapBuilder.Build(scene, MapAlone).Find(outside, deep).Reason);
        var map = AirMapBuilder.Build(scene);
        Assert.Equal(map.RegionAt(outside), map.RegionAt(deep));
        Sound(scene, map.Find(outside, deep));
        Sound(scene, map.Find(deep, outside));
        // Built for the places outside alone, as in game, the map keeps what lies near the gate and no more.
        var kept = AirMapBuilder.Build(scene, null, [outside], out _);
        Assert.True(kept.RegionAt(new(0.5f, 4, 4)) >= 0);
        Sound(scene, kept.Find(outside, new(0.5f, 4, 4)));
        Assert.Equal(-1, kept.RegionAt(deep));
    }

    [Fact]
    public void ADoorTooLowIsLeftToWalking()
        => Assert.Equal(AirReason.DifferentRegions, AirMapBuilder.Build(Hall(3.5f)).Find(new(0, 5, -40), new(10, 5, 80)).Reason);

    [Fact]
    public void OverWaterSmallColumnsAreAirAndEndAtItsTop()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 60, 60, 0).Floor(0, 0, 60, 60, 11, DiveWater).Block(new(30, 0, 30), new(31, 20, 31)).Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 beside = new(32.5f, 12.5f, 30.5f), under = beside with { Y = 8 };

        Assert.True(map.FineCount > 0);
        Assert.True(map.Snap(beside, AirMode.Fly, out var free));
        Assert.Equal(beside, free);
        Assert.Equal(11, map.FloorUnder(beside)!.Value, 0.06f);
        Assert.Equal(11, map.DiveSurface(beside)!.Value.Y, 0.06f);
        Assert.Equal(-1, map.RegionAt(under));
        Assert.True(map.Snap(under, AirMode.Dive, out var wet) && Vector3.Distance(wet, under) > 1, "nothing changes for a diver");
    }

    [Fact]
    public void WaterTooShallowToDiveIntoHasNoSurfaceBesideAPillarEither()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 60, 60, 0).Floor(0, 0, 60, 60, 1.5f, DiveWater).Block(new(30, 0, 30), new(31, 20, 31)).Build();
        var map = AirMapBuilder.Build(scene);
        Vector3 open = new(10.5f, 3, 10.5f), beside = new(32.5f, 3, 30.5f);

        Assert.Equal(-1, AirMapBuilder.Build(scene, MapAlone).RegionAt(beside));
        Assert.True(map.RegionAt(open) >= 0 && map.RegionAt(beside) >= 0);
        Assert.Null(map.DiveSurface(open));
        Assert.Null(map.DiveSurface(beside));
    }

    [Theory]
    [InlineData(42)]
    [InlineData(58)]
    public void AWayOutOfTheSmallColumnsReachIsFreeByTheSearchsOwnCheck(int seed)
    {
        // Under a lid, so that the ways wind between the blocks. A leg the search takes and its own check then refuses throws all the
        // smoothing away: the character would fly from the middle of one column to the middle of the next. These worlds had one each.
        var random = new Random(seed);
        var world = new ZoneScene.Builder().Floor(0, 0, 90, 90, 0);
        for (var i = 0; i < 110; i++)
        {
            Vector3 at = new(random.NextSingle() * 86, random.Next(3) == 0 ? random.NextSingle() * 26 : 0, random.NextSingle() * 86);
            world.Block(at, at + new Vector3(0.4f + random.NextSingle() * 7, 1 + random.NextSingle() * 34, 0.4f + random.NextSingle() * 7));
        }
        var map = AirMapBuilder.Build(world.Block(new(0, 36, 0), new(90, 38, 90)).Build());
        Vector3 Spot() => new(random.NextSingle() * 90, 1.5f + random.NextSingle() * 32, random.NextSingle() * 90);
        var asked = 0;
        for (var i = 0; i < 400; i++)
        {
            Vector3 from = Spot(), to = Spot();
            if (map.RegionAt(from) < 0 || map.RegionAt(from) != map.RegionAt(to) || Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z)) < 34) continue;
            var way = Corners(map.Find(from, to));
            asked++;
            for (var k = 1; k < way.Count; k++)
                Assert.True(map.Sight(way[k - 1], way[k], false, FineUse.Near(from, to)), $"leg {k} of the way from {from} to {to} is refused, {way.Count} corners");
        }
        Assert.True(asked > 100, $"only {asked} ways");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void InCrowdedWorldsNothingSolidIsFreeAndWhatIsFreeIsReached(int seed)
    {
        var random = new Random(seed);
        var world = new ZoneScene.Builder().Floor(0, 0, 80, 80, 0);
        var blocks = new List<Box3>();
        for (var i = 0; i < 60; i++)
        {
            Vector3 at = new(random.NextSingle() * 76, random.Next(3) == 0 ? random.NextSingle() * 16 : 0, random.NextSingle() * 76);
            var size = new Vector3(0.4f + random.NextSingle() * 6, 1 + random.NextSingle() * 14, 0.4f + random.NextSingle() * 6);
            blocks.Add(new Box3(at, at + size));
            world.Block(at, at + size);
        }
        var scene = world.Build();
        var map = AirMapBuilder.Build(scene, null, [new Vector3(40, 40, 40)], out _);
        var alone = AirMapBuilder.Build(scene, MapAlone, [new Vector3(40, 40, 40)], out _);
        int gained = 0, fits = 0, free = 0;
        for (var i = 0; i < 1500; i++)
        {
            var p = new Vector3(random.NextSingle() * 80, 1.5f + random.NextSingle() * 16, random.NextSingle() * 80);
            var room = blocks.Min(b => Room(b, p));
            var mine = map.RegionAt(p) >= 0;
            if (mine) Assert.True(room >= 0.499f, $"{p} is free, {room} from a block");
            if (alone.RegionAt(p) >= 0) Assert.True(mine, $"{p} was free on the map alone");
            else if (mine)
            {
                gained++;
                if (gained % 8 == 0) Sound(scene, map.Find(new Vector3(40, 40, 40), p));
            }
            if (room < 1.6f) continue;
            fits++;
            if (mine) free++;
        }
        Assert.True(gained > 100, $"only {gained} points gained");
        Assert.True(free >= fits * 0.9, $"{free} of {fits} points with room are free");

        // Sideways from a block beside or under the body, or up and down to one over or under it.
        static float Room(Box3 b, Vector3 p)
        {
            var across = new Vector2(MathF.Max(0, MathF.Max(b.Min.X - p.X, p.X - b.Max.X)), MathF.Max(0, MathF.Max(b.Min.Z - p.Z, p.Z - b.Max.Z))).Length();
            return MathF.Max(across, MathF.Max(b.Min.Y - p.Y, p.Y - b.Max.Y));
        }
    }

    [Fact]
    public void AMapReadBackHasTheSameSmallColumns()
    {
        var map = AirMapBuilder.Build(Hall(8), null, [new Vector3(0, 5, -40)], out _);
        using var stream = new MemoryStream();
        map.Save(stream);
        stream.Position = 0;
        var back = AirMap.Load(stream);

        Assert.True(map.FineCount > 0);
        Assert.Equal((map.FineCount, map.Settings), (back.FineCount, back.Settings));
        Assert.Equal(map.Regions, back.Regions);
        var random = new Random(3);
        for (var i = 0; i < 2000; i++)
        {
            var p = new Vector3(random.NextSingle() * 60 - 30, random.NextSingle() * 34, random.NextSingle() * 30 - 10);
            Assert.Equal(map.RegionAt(p), back.RegionAt(p));
            Assert.Equal(map.FloorUnder(p), back.FloorUnder(p));
        }
        Assert.Equal(map.Find(new(0, 5, -40), new(0.5f, 4, 4)).Points, back.Find(new(0, 5, -40), new(0.5f, 4, 4)).Points);
        // Cut down to the same places again it stays what it was.
        Assert.Equal(map.FineCount, map.Keep([new Vector3(0, 5, -40)]).FineCount);
    }
}
