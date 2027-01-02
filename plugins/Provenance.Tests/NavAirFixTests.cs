using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Xunit;

namespace Provenance.Tests;

/// <summary>The flight map's fixes after its review.</summary>
public class NavAirFixTests
{
    /// <summary>Every span of a column, low and high.</summary>
    private static List<(float, float)> Spans(AirMapBuilder.SpanGrid grid, int column)
    {
        var list = new List<(float, float)>();
        for (var s = grid.Head[column]; s >= 0; s = grid.Pool[s].Next) list.Add((grid.Pool[s].Lo, grid.Pool[s].Hi));
        return list;
    }

    [Fact]
    public void StrictProofRejectsTerrainAboveEvenWithAnotherFloorBelow()
    {
        var clear = new AirProofResult(0, 3, 0, 1, Vector3.Zero);
        Assert.True(clear.Safe(1, AirMode.Fly));
        Assert.False((clear with { UnderTerrain = 1 }).Safe(1, AirMode.Fly));
    }

    [Fact]
    public void ATriangleCutOffAtTheGridsEdgeCoversTheSameColumnsAsOnAWiderGrid()
    {
        // Large sloped triangles that start west of the grid's first column: the columns the grid holds must get the
        // same spans as on a grid wide enough to hold the whole triangle.
        var random = new Random(9);
        for (var round = 0; round < 400; round++)
        {
            Vector3 P(float x0, float x1) => new(x0 + random.NextSingle() * (x1 - x0), random.NextSingle() * 30, random.NextSingle() * 40);
            var a = P(-30, -2);
            var b = P(10, 40);
            var c = P(-30, 40);
            const float cell = 2;
            var narrow = new AirMapBuilder.SpanGrid(25 * 25, ground: false);
            var wide = new AirMapBuilder.SpanGrid(40 * 25, ground: false);
            new AirMapBuilder.Raster(0, 0, 25, 25, cell).Add(a, b, c, narrow, AirFacing.Up, false, false);
            new AirMapBuilder.Raster(-30, 0, 40, 25, cell).Add(a, b, c, wide, AirFacing.Up, false, false);
            for (var z = 0; z < 25; z++)
                for (var x = 0; x < 25; x++)
                {
                    var n = Spans(narrow, z * 25 + x);
                    var w = Spans(wide, z * 40 + x + 15);
                    Assert.Equal(w.Count, n.Count);
                    for (var i = 0; i < n.Count; i++)
                    {
                        Assert.True(MathF.Abs(n[i].Item1 - w[i].Item1) < 0.01f && MathF.Abs(n[i].Item2 - w[i].Item2) < 0.01f,
                            $"round {round}, column ({x}, {z}): {n[i]} on the narrow grid, {w[i]} on the wide one");
                    }
                }
        }
    }

    /// <summary>A closed room seen from inside: a floor facing up, a ceiling facing down, walls facing in.</summary>
    private static void Room(ZoneScene.Builder builder, Vector3 min, Vector3 max)
    {
        var v = new[]
        {
            new Vector3(min.X, min.Y, min.Z), new Vector3(max.X, min.Y, min.Z), new Vector3(max.X, min.Y, max.Z), new Vector3(min.X, min.Y, max.Z),
            new Vector3(min.X, max.Y, min.Z), new Vector3(max.X, max.Y, min.Z), new Vector3(max.X, max.Y, max.Z), new Vector3(min.X, max.Y, max.Z),
        };
        // A box's triangles facing out, each turned round.
        var outward = new[] { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6, 0, 4, 5, 0, 5, 1, 1, 5, 6, 1, 6, 2, 2, 6, 7, 2, 7, 3, 3, 7, 4, 3, 4, 0 };
        var inward = new int[outward.Length];
        for (var t = 0; t < outward.Length; t += 3) (inward[t], inward[t + 1], inward[t + 2]) = (outward[t], outward[t + 2], outward[t + 1]);
        builder.Place(builder.Mesh(v, inward), Matrix4x4.Identity);
    }

    [Fact]
    public void PlacementsOutsideTheWorldOrNotNumbersDontStopTheFlightMap()
    {
        // The Lakeland's files place something beyond the scene's limit: the flight builder's look for where the zone
        // really is indexed its coarse grid with that placement's centre and threw. Such placements are left out there
        // as the scene leaves them out of its bounds.
        var builder = new ZoneScene.Builder().Floor(0, 0, 64, 64, 0);
        builder.Place(builder.Mesh(new[] { new Vector3(40000, 0, 40000), new Vector3(40010, 0, 40000), new Vector3(40000, 0, 40010) }, new[] { 0, 1, 2 }), Matrix4x4.Identity);
        builder.Place(builder.Mesh(new[] { new Vector3(-30000, 5, 10), new Vector3(30000, 5, 10), new Vector3(0, 5, 12) }, new[] { 0, 1, 2 }), Matrix4x4.Identity);
        builder.Place(builder.Mesh(new[] { new Vector3(2, 0, 2), new Vector3(float.NaN, 0, 4), new Vector3(4, 0, 2) }, new[] { 0, 1, 2 }), Matrix4x4.Identity);
        var scene = builder.Build();

        var map = AirMapBuilder.Build(scene, new AirSettings());

        Assert.True(map.PlaceCount > 0);
    }

    [Fact]
    public void KeepingFreeSpaceHoldsForMoreSpacesThanAByteCounts()
    {
        // 260 closed rooms, a point in each: then two points in each. Every room is kept either way, whole.
        var builder = new ZoneScene.Builder();
        var centres = new List<Vector3>();
        for (var i = 0; i < 260; i++)
        {
            var at = new Vector3(i % 17 * 30, 0, i / 17 * 30);
            Room(builder, at, at + new Vector3(24, 10, 24));
            centres.Add(at + new Vector3(12, 5, 12));
        }
        var scene = builder.Build();
        var twice = new List<Vector3>(centres);
        foreach (var c in centres) twice.Add(c + new Vector3(1, 0, 1));

        AirMapBuilder.Build(scene, null, centres, out var once);
        AirMapBuilder.Build(scene, null, twice, out var both);

        Assert.True(once.Kept > 260 * 64, $"every room kept ({once.Kept} places)");
        Assert.Equal(once.Kept, both.Kept);
    }

    /// <summary>A flat rectangle at one height facing up (or down), across x0..x1 and z0..z1.</summary>
    private static void Flat(ZoneScene.Builder builder, float x0, float x1, float z0, float z1, float y, bool up)
    {
        var v = new[] { new Vector3(x0, y, z0), new Vector3(x1, y, z0), new Vector3(x1, y, z1), new Vector3(x0, y, z1) };
        builder.Place(builder.Mesh(v, up ? new[] { 0, 2, 1, 0, 3, 2 } : new[] { 0, 1, 2, 0, 2, 3 }), Matrix4x4.Identity);
    }

    /// <summary>An upright rectangle at x = <paramref name="x"/> across z0..z1 and y0..y1, facing +X or -X.</summary>
    private static void WallX(ZoneScene.Builder builder, float x, float z0, float z1, float y0, float y1, bool facingPlus)
    {
        var v = new[] { new Vector3(x, y0, z0), new Vector3(x, y0, z1), new Vector3(x, y1, z1), new Vector3(x, y1, z0) };
        builder.Place(builder.Mesh(v, facingPlus ? new[] { 0, 2, 1, 0, 3, 2 } : new[] { 0, 1, 2, 0, 2, 3 }), Matrix4x4.Identity);
    }

    /// <summary>An upright rectangle at z = <paramref name="z"/> across x0..x1 and y0..y1, facing +Z or -Z.</summary>
    private static void WallZ(ZoneScene.Builder builder, float z, float x0, float x1, float y0, float y1, bool facingPlus)
    {
        var v = new[] { new Vector3(x0, y0, z), new Vector3(x1, y0, z), new Vector3(x1, y1, z), new Vector3(x0, y1, z) };
        builder.Place(builder.Mesh(v, facingPlus ? new[] { 0, 1, 2, 0, 2, 3 } : new[] { 0, 2, 1, 0, 3, 2 }), Matrix4x4.Identity);
    }

    private static ZoneScene TwoRooms()
    {
        var builder = new ZoneScene.Builder();
        Flat(builder, 0, 20, 0, 20, 0, up: true);
        Flat(builder, 0, 20, 0, 20, 7, up: false);
        Flat(builder, 20, 40, 0, 20, 4.9f, up: true);
        WallX(builder, 20, 0, 20, 0, 4.9f, facingPlus: false);
        WallX(builder, 0, 0, 20, 0, 7, facingPlus: true);
        WallX(builder, 40, 0, 20, 4.9f, 12, facingPlus: false);
        WallZ(builder, 0, 0, 20, 0, 7, facingPlus: true);
        WallZ(builder, 20, 0, 20, 0, 7, facingPlus: false);
        WallZ(builder, 0, 20, 40, 4.9f, 12, facingPlus: true);
        WallZ(builder, 20, 20, 40, 4.9f, 12, facingPlus: false);
        return builder.Build();
    }

    [Theory]
    [InlineData(4f, false)]
    [InlineData(2f, true)]
    public void NeighboursJoinOnlyWhenTheirFreeSpaceOverlapsByTheMinimumGap(float minGap, bool joined)
    {
        // A room from 0 up to 7, open on one side to a yard whose floor lies at 4.9, under the open sky: their free space
        // overlaps from 4.9 to 7, by 2.1 yalms, less than a minimum gap of 4 and more than one of 2. Each column's own
        // free space is taller than 4, so only the rule for joining neighbours tells them apart.
        var scene = TwoRooms();
        var settings = new AirSettings { Margin = 1, MinGap = minGap, Widen = 0, SnapRegion = 8 };

        var map = AirMapBuilder.Build(scene, settings);
        Vector3 left = new(10, 3.5f, 10), right = new(30, 8.5f, 10);
        int a = map.RegionAt(left), b = map.RegionAt(right);

        Assert.True(a >= 0 && b >= 0, $"both rooms are free ({a}, {b})");
        Assert.Equal(joined, a == b);
        Assert.Equal(joined ? AirEnd.Complete : AirEnd.NoRoute, map.Find(left, right).End);
    }

    [Fact]
    public void ACutOffOrLyingSavedMapIsTurnedAwayBeforeAnythingIsMade()
    {
        var map = AirMapBuilder.Build(TwoRooms());
        using var stream = new System.IO.MemoryStream();
        map.Save(stream);
        var bytes = stream.ToArray();
        Assert.Equal(map.PlaceCount, AirMap.Load(new System.IO.MemoryStream(bytes)).PlaceCount);

        foreach (var keep in new[] { bytes.Length - 1, bytes.Length / 2, 70, 20, 3 })
            Assert.Throws<System.IO.InvalidDataException>(() => AirMap.Load(new System.IO.MemoryStream(bytes[..keep])));

        // A header that claims a grid of 60,000 by 60,000 columns and two billion places, over a few bytes.
        var lying = (byte[])bytes.Clone();
        var header = 4 + 2 + 4 * 15 + 4 + 4;
        BitConverter.GetBytes(60_000).CopyTo(lying, header);
        BitConverter.GetBytes(60_000).CopyTo(lying, header + 4);
        Assert.Throws<System.IO.InvalidDataException>(() => AirMap.Load(new System.IO.MemoryStream(lying)));
        var many = (byte[])bytes.Clone();
        BitConverter.GetBytes(2_000_000_000).CopyTo(many, header + 8 + 4 + 4 + 2);
        Assert.Throws<System.IO.InvalidDataException>(() => AirMap.Load(new System.IO.MemoryStream(many)));
    }

    [Fact]
    public void TheProofReadsTheMaterialsItselfAndTellsFlyingThroughFromDivingInAndFromSolid()
    {
        // A wall that stops walkers only, a plain wall, a lake one can dive into and one one can't; terrain under all.
        var builder = new ZoneScene.Builder().Floor(0, 0, 90, 20, 0);
        WallX(builder, 10, 0, 20, 0, 10, facingPlus: false);
        builder.Place(builder.Mesh(new[] { new Vector3(20, 0, 0), new Vector3(20, 0, 20), new Vector3(20, 10, 20), new Vector3(20, 10, 0) }, new[] { 0, 1, 2, 0, 2, 3 }, Surfaces.WalkersOnly), Matrix4x4.Identity);
        builder.Floor(30, 0, 60, 20, 3, Surfaces.Water | Surfaces.Switched);
        builder.Floor(60, 0, 90, 20, 3, Surfaces.Water);
        var proof = new AirProof(builder.Build());

        var throughPass = proof.Check(new[] { new Vector3(15, 5, 10), new Vector3(25, 5, 10) });
        var throughWall = proof.Check(new[] { new Vector3(5, 5, 10), new Vector3(15, 5, 10) });
        var diving = proof.Check(new[] { new Vector3(40, 6, 10), new Vector3(45, 1, 10) });
        var intoSolidWater = proof.Check(new[] { new Vector3(70, 6, 10), new Vector3(75, 1, 10) });

        Assert.Equal((0, 1, 0, 0), (throughPass.Crossings, throughPass.FlyThrough, throughPass.DiveEntries, throughPass.WaterCrossings));
        Assert.Equal((1, 0, 0, 0), (throughWall.Crossings, throughWall.FlyThrough, throughWall.DiveEntries, throughWall.WaterCrossings));
        Assert.Equal((0, 0, 1, 0), (diving.Crossings, diving.FlyThrough, diving.DiveEntries, diving.WaterCrossings));
        Assert.Equal((0, 0, 0, 1), (intoSolidWater.Crossings, intoSolidWater.FlyThrough, intoSolidWater.DiveEntries, intoSolidWater.WaterCrossings));
        // Only a flight that touches no water at all, and through nothing solid by the proof's reading, is safe.
        Assert.True(throughPass.Safe(0, AirMode.Fly));
        Assert.False(throughWall.Safe(0, AirMode.Fly));
        Assert.False(diving.Safe(0, AirMode.Fly));
        Assert.True(diving.Safe(0, AirMode.Either));
        Assert.False(intoSolidWater.Safe(0, AirMode.Either));
        Assert.Equal(ProofKind.DiveWater, AirProof.KindOf(Surfaces.Water | Surfaces.Switched));
        Assert.Equal(ProofKind.Water, AirProof.KindOf(Surfaces.Water));
        Assert.Equal(ProofKind.FlyThrough, AirProof.KindOf(Surfaces.Fishing));
        Assert.Equal(ProofKind.FlyThrough, AirProof.KindOf(Surfaces.DiveRoof | 0x2000UL));
        Assert.Equal(ProofKind.Solid, AirProof.KindOf(Surfaces.LandingBarred | 0x2000UL));
        Assert.Equal(ProofKind.Solid, AirProof.KindOf(Surfaces.Fishing | 0x2000UL));
        // Under the terrain's own floor, by the brief's strict test; over it, not.
        Assert.True(proof.UnderTerrainAt(new Vector3(5, -2, 5)));
        Assert.False(proof.UnderTerrainAt(new Vector3(5, 2, 5)));
    }
}
