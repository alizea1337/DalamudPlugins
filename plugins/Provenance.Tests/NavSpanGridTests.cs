using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

public class NavSpanGridTests
{
    private const float Cell = 0.2f;

    /// <summary>The spans of every column of a grid, in world cells: (world column, world row) to (bottom, top, area) lists.</summary>
    private static Dictionary<(int, int), List<(int, int, int)>> World(SpanGrid grid)
    {
        var all = new Dictionary<(int, int), List<(int, int, int)>>();
        for (var z = 0; z < grid.Height; z++)
            for (var x = 0; x < grid.Width; x++)
            {
                var list = new List<(int, int, int)>();
                for (var s = grid.First(x, z); s != -1; s = grid.Next(s)) list.Add((grid.Min(s) + grid.BaseY, grid.Max(s) + grid.BaseY, grid.Area(s)));
                if (list.Count > 0) all[(x + grid.OriginX, z + grid.OriginZ)] = list;
            }
        return all;
    }

    [Fact]
    public void ATriangleGivesTheSameCellsWhicheverGridItIsCutInto()
    {
        // Corners on whole multiples of a cell (as game geometry often is), steps of exactly the climb, and grids that
        // start at different columns and different heights: every column the two grids share must hold the same spans.
        var random = new Random(3);
        for (var round = 0; round < 300; round++)
        {
            var verts = new float[9 * 4];
            var areas = new int[4];
            for (var t = 0; t < 4; t++)
            {
                for (var k = 0; k < 3; k++)
                {
                    verts[t * 9 + k * 3] = random.Next(0, 60) * Cell + (random.Next(3) == 0 ? random.NextSingle() * Cell : 0);
                    verts[t * 9 + k * 3 + 1] = 10f + random.Next(0, 6) * 0.6f + (round % 2 == 0 ? 0 : random.NextSingle());
                    verts[t * 9 + k * 3 + 2] = random.Next(0, 60) * Cell;
                }
                areas[t] = 10 + t;
            }
            var a = new SpanGrid();
            var b = new SpanGrid();
            a.Reset(40, 70, 0, -5, random.Next(-400, 40), Cell, Cell);
            b.Reset(40, 70, 25, -5, random.Next(-400, 40), Cell, Cell);
            a.Rasterize(verts, areas, 4, 3);
            b.Rasterize(verts, areas, 4, 3);

            var inA = World(a);
            var inB = World(b);
            for (var x = 25; x < 40; x++)
                for (var z = -5; z < 65; z++)
                {
                    var has = inA.TryGetValue((x, z), out var sa);
                    Assert.Equal(has, inB.TryGetValue((x, z), out var sb));
                    if (has) Assert.Equal(sa, sb);
                }
        }
    }

    [Fact]
    public void AFlatTriangleBecomesOneCellHighSpansOverItsArea()
    {
        var grid = new SpanGrid();
        grid.Reset(20, 20, 0, 0, 0, Cell, Cell);
        // A right triangle of two yalms a side, at a height of one yalm (five cells).
        grid.Rasterize(new[] { 0.1f, 1f, 0.1f, 0.1f, 1f, 2.1f, 2.1f, 1f, 0.1f }, new[] { 20 }, 1, 3);

        var cells = World(grid);
        Assert.Contains((0, 0), cells.Keys);
        Assert.Equal(new List<(int, int, int)> { (5, 6, 20) }, cells[(0, 0)]);
        Assert.DoesNotContain((10, 10), cells.Keys);
        Assert.InRange(cells.Count, 50, 70);
    }

    [Fact]
    public void SpansThatTouchMergeAndTheHigherAreaWinsNearTheTop()
    {
        var grid = new SpanGrid();
        grid.Reset(4, 4, 0, 0, 0, Cell, Cell);
        grid.Add(1, 1, 0, 10, 0, 3);
        grid.Add(1, 1, 10, 12, 20, 3);  // touches the first: merged, its top within the threshold, the walkable area wins
        grid.Add(1, 1, 30, 31, 5, 3);   // apart: a second span above

        var spans = World(grid)[(1, 1)];
        Assert.Equal(new List<(int, int, int)> { (0, 12, 20), (30, 31, 5) }, spans);
        Assert.Equal(2, grid.Count);

        grid.Add(1, 1, 5, 25, 0, 3);    // swallows the lower span; its top is far above, so it stays solid
        Assert.Equal(new List<(int, int, int)> { (0, 25, 0), (30, 31, 5) }, World(grid)[(1, 1)]);
    }
}
