using System;
using System.Collections.Generic;
using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Recast;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

/// <summary>Our span grid's filters, compact field and shape fill against DotRecast's own, on small fixtures.</summary>
public class NavSpanGridDotRecastTests
{
    private const float Cell = 0.2f;
    private const int Size = 14, Climb = 3, Height = 10;

    /// <summary>The same random spans in our grid and in DotRecast's height field.</summary>
    private static (SpanGrid Ours, RcHeightfield Theirs) Fixture(int seed)
    {
        var random = new Random(seed);
        var ours = new SpanGrid();
        ours.Reset(Size, Size, 0, 0, 0, Cell, Cell);
        var theirs = new RcHeightfield(Size, Size, RcVec3f.Zero, new RcVec3f(Size * Cell, 100, Size * Cell), Cell, Cell, 2);
        for (var z = 0; z < Size; z++)
            for (var x = 0; x < Size; x++)
            {
                // A ground of gently varying height, sometimes a hole, a ledge, a roof or a box on it.
                var ground = 20 + (x + z) / 3 + random.Next(3);
                var spans = new List<(int, int, int)>();
                if (random.Next(12) != 0) spans.Add((ground - 4, ground, random.Next(4) == 0 ? 0 : 20 + random.Next(2)));
                if (random.Next(6) == 0) spans.Add((ground + 1 + random.Next(4), ground + 3 + random.Next(4), random.Next(2) == 0 ? 0 : 20));
                if (random.Next(5) == 0) spans.Add((ground + 6 + random.Next(12), ground + 20 + random.Next(6), random.Next(3) == 0 ? 20 : 0));
                foreach (var (min, max, area) in spans)
                {
                    ours.Add(x, z, min, max, area, Climb);
                    RcRasterizations.AddSpan(theirs, x, z, min, max, area, Climb);
                }
            }
        return (ours, theirs);
    }

    private static List<(int, int, int)> Column(RcHeightfield field, int x, int z)
    {
        var list = new List<(int, int, int)>();
        for (var s = field.spans[x + z * field.width]; s != null; s = s.next) list.Add((s.smin, s.smax, s.area));
        return list;
    }

    private static void SameSpans(SpanGrid ours, RcHeightfield theirs)
    {
        var mine = ours.ToHeightfield(2, 100);
        for (var z = 0; z < Size; z++)
            for (var x = 0; x < Size; x++)
                Assert.Equal(Column(theirs, x, z), Column(mine, x, z));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TheSpansThemselvesAgree(int seed)
    {
        var (ours, theirs) = Fixture(seed);
        SameSpans(ours, theirs);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void LowHangingObstaclesAreFilteredAsDotRecastDoes(int seed)
    {
        var (ours, theirs) = Fixture(seed);
        ours.FilterLowHangingObstacles(Climb, RcRecast.RC_NULL_AREA);
        RcFilters.FilterLowHangingWalkableObstacles(new RcContext(), Climb, theirs);
        SameSpans(ours, theirs);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void LedgesAreFilteredAsDotRecastDoes(int seed)
    {
        var (ours, theirs) = Fixture(seed);
        ours.FilterLedges(Height, Climb, RcRecast.RC_NULL_AREA);
        RcFilters.FilterLedgeSpans(new RcContext(), Height, Climb, theirs);
        SameSpans(ours, theirs);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void LowRoomIsFilteredAsDotRecastDoes(int seed)
    {
        var (ours, theirs) = Fixture(seed);
        ours.FilterLowHeight(Height, RcRecast.RC_NULL_AREA);
        RcFilters.FilterWalkableLowHeightSpans(new RcContext(), Height, theirs);
        SameSpans(ours, theirs);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TheCompactFieldIsDotRecasts(int seed)
    {
        var (ours, theirs) = Fixture(seed);
        var mine = ours.ToCompact(Height, Climb, 2, 100, RcRecast.RC_NULL_AREA);
        var theirsCompact = RcCompacts.BuildCompactHeightfield(new RcContext(), Height, Climb, theirs);

        Assert.Equal(theirsCompact.spanCount, mine.spanCount);
        Assert.True(mine.spanCount > 50);
        for (var c = 0; c < Size * Size; c++) Assert.Equal((theirsCompact.cells[c].index, theirsCompact.cells[c].count), (mine.cells[c].index, mine.cells[c].count));
        for (var i = 0; i < mine.spanCount; i++)
        {
            Assert.Equal((theirsCompact.spans[i].y, theirsCompact.spans[i].h, theirsCompact.spans[i].con, theirsCompact.spans[i].reg), (mine.spans[i].y, mine.spans[i].h, mine.spans[i].con, mine.spans[i].reg));
            Assert.Equal(theirsCompact.areas[i], mine.areas[i]);
        }
        Assert.Equal(theirsCompact.bmin, mine.bmin);
    }

    [Fact]
    public void WatershedBlurIncludesDiagonalsAndWallsAcrossAFlatTile()
    {
        var grid = new SpanGrid();
        grid.Reset(Size, Size, 0, 0, 0, Cell, Cell);
        for (var z = 0; z < Size; z++)
            for (var x = 0; x < Size; x++)
                if (x != 4 || z != 4) grid.Add(x, z, 0, 1, 20, Climb);

        var field = grid.ToCompact(Height, Climb, 2, 100, RcRecast.RC_NULL_AREA);
        RcRegions.BuildDistanceField(new RcContext(), field);
        var expected = (int[])field.dist.Clone();
        Assert.True(field.maxDistance > 2);
        new WatershedDistances().Build(field);
        Assert.Equal(expected, field.dist[..field.spanCount]);
    }

    [Fact]
    public void ReusedWatershedDistancesMatchDotRecastAcrossDifferentTiles()
    {
        var buffers = new WatershedDistances();
        foreach (var seed in new[] { 1, 5, 2, 1 })
        {
            var (ours, theirs) = Fixture(seed);
            var expected = RcCompacts.BuildCompactHeightfield(new RcContext(), Height, Climb, theirs);
            RcRegions.BuildDistanceField(new RcContext(), expected);
            var field = ours.ToCompact(Height, Climb, 2, 100, RcRecast.RC_NULL_AREA);
            buffers.Build(field);
            Assert.Equal(expected.maxDistance, field.maxDistance);
            Assert.Equal(expected.dist, field.dist[..field.spanCount]);
        }
    }

    [Fact]
    public void ACompactFieldHandedOutLosesItsCellsWhenTheNextIsMade()
    {
        var (ours, _) = Fixture(1);
        var first = ours.ToCompact(Height, Climb, 2, 100, RcRecast.RC_NULL_AREA);
        Assert.NotNull(first.cells);
        var second = ours.ToCompact(Height, Climb, 2, 100, RcRecast.RC_NULL_AREA);
        Assert.Null(first.cells);
        Assert.NotNull(second.cells);
    }

    [Fact]
    public void AClosedBoxIsFilledColumnByColumnAsDotRecastFillsIt()
    {
        // A box turned and placed off the grid's lines; the column of every cell it covers wholly is filled from its
        // lowest to its highest cell, as DotRecast's convex fill does.
        var world = Matrix4x4.CreateScale(1.3f, 0.9f, 0.7f) * Matrix4x4.CreateRotationY(0.4f) * Matrix4x4.CreateTranslation(1.37f, 2.11f, 1.29f);
        var corners = new Vector3[8];
        for (var i = 0; i < 8; i++) corners[i] = Vector3.Transform(new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1), world);
        int[] tris = { 0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3 };
        var ours = new SpanGrid();
        ours.Reset(Size, Size, 0, 0, 0, Cell, Cell);
        var extent = new ColumnExtent();
        extent.Reset(Size, Size);
        for (var t = 0; t < tris.Length; t += 3)
            ours.Widen(new SpanGrid.Corners(corners[tris[t]], corners[tris[t + 1]], corners[tris[t + 2]]), extent);
        var theirs = new RcHeightfield(Size, Size, RcVec3f.Zero, new RcVec3f(Size * Cell, 100, Size * Cell), Cell, Cell, 2);
        var flat = new float[24];
        for (var i = 0; i < 8; i++) (flat[i * 3], flat[i * 3 + 1], flat[i * 3 + 2]) = (corners[i].X, corners[i].Y, corners[i].Z);
        RcFilledVolumeRasterization.RasterizeConvex(theirs, flat, tris, 1, Climb, new RcContext());

        var ourColumns = new Dictionary<(int, int), (int, int)>();
        foreach (var (x, z, low, high) in extent.Columns()) ourColumns[(x, z)] = (low, high);
        var compared = 0;
        for (var z = 1; z < Size - 1; z++)
            for (var x = 1; x < Size - 1; x++)
            {
                // Cells the box covers wholly (it and all eight neighbours touched by both): there the two fills are
                // the same shape; at its rim a cell it only grazes may round either way.
                var whole = true;
                for (var dz = -1; dz <= 1 && whole; dz++)
                    for (var dx = -1; dx <= 1 && whole; dx++)
                        whole = ourColumns.ContainsKey((x + dx, z + dz)) && theirs.spans[x + dx + (z + dz) * Size] != null;
                if (!whole) continue;
                var s = theirs.spans[x + z * Size];
                Assert.Null(s.next);
                Assert.Equal((s.smin, s.smax), ourColumns[(x, z)]);
                compared++;
            }
        Assert.True(compared > 20, $"compared {compared} columns");
    }

    [Fact]
    public void GeometryAboveTheGridsTopIsCountedNotLost()
    {
        var grid = new SpanGrid();
        grid.Reset(4, 4, 0, 0, 0, Cell, Cell);
        var high = (SpanGrid.MaxHeight + 50) * Cell;
        grid.Rasterize(new SpanGrid.Corners(new Vector3(0.1f, high, 0.1f), new Vector3(0.1f, high, 0.7f), new Vector3(0.7f, high, 0.1f)), 20, Climb);

        Assert.True(grid.Clipped > 0);
    }

    [Fact]
    public void AShapesFillReachingBelowTheGridIsClampedNotCounted()
    {
        var grid = new SpanGrid();
        grid.Reset(4, 4, 0, 0, 100, Cell, Cell);
        var extent = new ColumnExtent();
        extent.Reset(4, 4);
        // A side of a closed shape from well under the grid's bottom (cell 100, 20 yalms) up into it.
        grid.Widen(new SpanGrid.Corners(new Vector3(0.1f, 5, 0.1f), new Vector3(0.1f, 25, 0.1f), new Vector3(0.7f, 25, 0.7f)), extent);

        Assert.Equal(0, grid.Clipped);
        Assert.Contains(extent.Columns(), c => c.Low == 0 && c.High > 0);
        // Real geometry under the bottom is still counted.
        grid.Rasterize(new SpanGrid.Corners(new Vector3(0.1f, 5, 0.1f), new Vector3(0.1f, 5, 0.7f), new Vector3(0.7f, 5, 0.1f)), 20, Climb);
        Assert.True(grid.Clipped > 0);
    }
}
