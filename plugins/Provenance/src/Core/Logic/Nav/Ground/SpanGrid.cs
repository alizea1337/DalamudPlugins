/*
Adapted from DotRecast (RcRasterizations.cs, RcFilters.cs, RcCompacts.cs; see NOTICE.md for what was changed).

Copyright (c) 2009-2010 Mikko Mononen memon@inside.org
recast4j copyright (c) 2015-2019 Piotr Piastucki piotr@jtilia.org
DotRecast Copyright (c) 2023-2024 Choi Ikpil ikpil@naver.com

This software is provided 'as-is', without any express or implied
warranty.  In no event will the authors be held liable for any damages
arising from the use of this software.
Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it
freely, subject to the following restrictions:
1. The origin of this software must not be misrepresented; you must not
 claim that you wrote the original software. If you use this software
 in a product, an acknowledgment in the product documentation would be
 appreciated but is not required.
2. Altered source versions must be plainly marked as such, and must not be
 misrepresented as being the original software.
3. This notice may not be removed or altered from any source distribution.
*/
using System;
using System.Collections.Generic;
using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Recast;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>
/// The solid columns of one tile while it is being built: triangles cut into cells and turned into spans (a solid
/// stretch of a column from a bottom to a top, counted in cell heights), as Recast's height field holds them. One grid
/// belongs to one builder and is reused from tile to tile; its spans live in one array that only grows, so building a
/// tile makes no object per span.
/// </summary>
/// <remarks>
/// <para>
/// The cutting is DotRecast's (<c>RcRasterizations.RasterizeTri</c>, <c>DividePoly</c> and <c>AddSpan</c>, zlib
/// licence, credited in NOTICE.md), changed in three ways. Cells are counted on one grid for the whole world: a cell's
/// sides lie at whole multiples of the cell size from the world's origin and a span's ends at whole multiples of the
/// cell height, worked out in double precision from the world coordinates. A point therefore falls in the same cell
/// whichever tile is built round it, so two tiles agree about every cell they share; with Recast's own sums (in
/// single precision, from each tile's own corner) a floor lying right on a cell boundary could round one way in one
/// tile and the other way in the next, and a stair whose steps are exactly the climb became a ledge in one of them,
/// leaving a seam at the tile border. A triangle reaching past the grid's first row or column is cut there (Recast
/// counted the part outside into the first cell). Spans are kept in a pooled array instead of one object each.
/// </para>
/// <para>
/// Recast's three span filters and its compact height field are DotRecast's too (<c>RcFilters</c> and
/// <c>RcCompacts.BuildCompactHeightfield</c>), run on these spans: the same integer sums, so the same result, without
/// an object per span (DotRecast's compact step makes a builder object for every span). <see cref="ToCompact"/> hands
/// the result to the steps that follow (regions, outlines, polygons), which stay DotRecast's.
/// </para>
/// </remarks>
internal sealed class SpanGrid
{
    /// <summary>The highest a span reaches, in cell heights above the grid's bottom (Recast's limit).</summary>
    public const int MaxHeight = RcRecast.RC_SPAN_MAX_HEIGHT;

    private struct Span
    {
        public int Min, Max, Area, Next;
        /// <summary>Whose its top is: <see cref="TopOfGround"/>, <see cref="TopOfPlaced"/> or <see cref="TopOfSmall"/>.</summary>
        public byte Top;
    }

    /// <summary>A span's top is the ground's (the terrain), a placed object's, or a small placed object's (stepped onto only within the placed climb).</summary>
    public const byte TopOfGround = 0, TopOfPlaced = 1, TopOfSmall = 2;

    private Span[] spans = new Span[1 << 15];
    private int[] heads = Array.Empty<int>();
    private int used, free = -1;

    /// <summary>A span of the compact field while it is being worked out: its floor, the room above it, and its links to the neighbours.</summary>
    private struct OpenSpan
    {
        public int Floor, Room, Neighbours;
        public bool Placed;
    }

    private OpenSpan[] openSpans = Array.Empty<OpenSpan>();
    private RcCompactCell[] cells = Array.Empty<RcCompactCell>();
    private readonly RcCompactSpanBuilder spanMaker = RcCompactSpanBuilder.NewBuilder();
    /// <summary>The compact field last handed out: it shares <see cref="cells"/>, so it is taken back when the next is made.</summary>
    private RcCompactHeightfield? handedOut;
    /// <summary>Recast's inverse cell sizes (single precision: exactly 5 for the game's fifth of a yalm).</summary>
    private double ics, ich;

    /// <summary>The three corners of a triangle in the world.</summary>
    public readonly record struct Corners(Vector3 A, Vector3 B, Vector3 C);

    /// <summary>Cells along X and Z.</summary>
    public int Width { get; private set; }
    public int Height { get; private set; }
    /// <summary>The grid's first column, row and height step, counted in cells from the world's origin.</summary>
    public int OriginX { get; private set; }
    public int OriginZ { get; private set; }
    public int BaseY { get; private set; }
    public float CellSize { get; private set; }
    public float CellHeight { get; private set; }

    /// <summary>How many spans the grid holds now.</summary>
    public int Count { get; private set; }

    /// <summary>One more than the highest span number handed out since the last <see cref="Reset"/> (for arrays kept per span).</summary>
    public int Used => used;

    /// <summary>
    /// How many pieces of triangles cut in with <see cref="Rasterize(in Corners, int, int)"/> since the last
    /// <see cref="Reset"/> lay above the grid's top (more than <see cref="MaxHeight"/> cells over its bottom) or under
    /// its bottom, and were cut off. A tile with any is not to be trusted (the builder makes it a tile with a
    /// problem). A shape's fill (<see cref="Widen"/>) is cut at the grid without counting.
    /// </summary>
    public int Clipped { get; private set; }

    /// <summary>Empties the grid and sets it over a new stretch of the world (the arrays are kept).</summary>
    public void Reset(int width, int height, int originX, int originZ, int baseY, float cellSize, float cellHeight)
    {
        (Width, Height, OriginX, OriginZ, BaseY, CellSize, CellHeight) = (width, height, originX, originZ, baseY, cellSize, cellHeight);
        // A cell's sides lie at whole numbers divided by these, so a point on a side lands in the same cell by either sum.
        (ics, ich) = (1f / cellSize, 1f / cellHeight);
        Clipped = 0;
        if (heads.Length < width * height) heads = new int[width * height];
        Array.Fill(heads, -1, 0, width * height);
        used = 0;
        free = -1;
        Count = 0;
    }

    /// <summary>The bottom of a column's spans, in order upwards; -1 when it has none.</summary>
    public int First(int x, int z) => heads[x + z * Width];

    public int Next(int span) => spans[span].Next;
    public int Min(int span) => spans[span].Min;
    public int Max(int span) => spans[span].Max;
    public int Area(int span) => spans[span].Area;

    /// <summary>For the bench: how many links between neighbouring floors the last <see cref="ToCompact"/> left out only because the higher was a small placed object's top.</summary>
    internal int PlacedCuts { get; private set; }

    /// <summary>For the bench: where those links were (cell and floor), when set.</summary>
    internal List<(int X, int Z, int Floor)>? CutCells { get; set; }
    public bool Placed(int span) => spans[span].Top == TopOfSmall;

    /// <summary>The span's top is the terrain's own.</summary>
    public bool Earth(int span) => spans[span].Top == TopOfGround;

    /// <summary>
    /// Adds a span to a column, merged with every span it overlaps or touches. Where the merged tops lie within
    /// <paramref name="mergeThreshold"/> cell heights of each other the higher area wins (Recast's rule: ground over
    /// water, "no landing" over landing, anything over solid). The merged span's top is whose the highest top is (the
    /// higher kind, <see cref="TopOfSmall"/> first, when the tops are level).
    /// </summary>
    public void Add(int x, int z, int min, int max, int area, int mergeThreshold, byte top = TopOfGround)
    {
        var column = x + z * Width;
        var previous = -1;
        var current = heads[column];
        while (current != -1)
        {
            ref var at = ref spans[current];
            if (at.Min > max) break;
            if (at.Max < min)
            {
                previous = current;
                current = at.Next;
                continue;
            }
            // Overlaps: take it into the new span and drop it.
            if (at.Min < min) min = at.Min;
            if (at.Max > max) top = at.Top;
            else if (at.Max == max && at.Top > top) top = at.Top;
            if (at.Max > max) max = at.Max;
            if (Math.Abs(max - at.Max) <= mergeThreshold && at.Area > area) area = at.Area;
            var next = at.Next;
            at.Next = free;
            free = current;
            Count--;
            if (previous != -1) spans[previous].Next = next;
            else heads[column] = next;
            current = next;
        }
        var made = New();
        spans[made] = new Span { Min = min, Max = max, Area = area, Top = top, Next = previous != -1 ? spans[previous].Next : heads[column] };
        if (previous != -1) spans[previous].Next = made;
        else heads[column] = made;
        Count++;
    }

    private int New()
    {
        if (free != -1)
        {
            var reused = free;
            free = spans[reused].Next;
            return reused;
        }
        if (used == spans.Length) Array.Resize(ref spans, spans.Length * 2);
        return used++;
    }

    /// <summary>Changes the area of a span.</summary>
    public void SetArea(int span, int area) => spans[span].Area = area;

    /// <summary>
    /// Cuts triangles into the grid: <paramref name="verts"/> holds nine numbers per triangle (three corners),
    /// <paramref name="areas"/> one area per triangle.
    /// </summary>
    /// <param name="tops">Per triangle, whose it is (<see cref="TopOfGround"/> and so on; none given: all the ground's).</param>
    public void Rasterize(ReadOnlySpan<float> verts, ReadOnlySpan<int> areas, int count, int mergeThreshold, ReadOnlySpan<byte> tops = default)
    {
        for (var t = 0; t < count; t++)
        {
            var v = verts.Slice(t * 9, 9);
            Cut(new Corners(new Vector3(v[0], v[1], v[2]), new Vector3(v[3], v[4], v[5]), new Vector3(v[6], v[7], v[8])), areas[t], mergeThreshold, null,
                t < tops.Length ? tops[t] : TopOfGround);
        }
    }

    /// <summary>Cuts one triangle into the grid: a span per cell it covers, of its area.</summary>
    public void Rasterize(in Corners triangle, int area, int mergeThreshold, byte top = TopOfGround) => Cut(triangle, area, mergeThreshold, null, top);

    /// <summary>
    /// Cuts one triangle of a closed shape into <paramref name="extent"/> instead of the grid: the low and high cell it
    /// reaches in each column, so that the shape can then be filled through.
    /// </summary>
    public void Widen(in Corners triangle, ColumnExtent extent) => Cut(triangle, 0, 0, extent);

    private void Cut(in Corners t, int area, int mergeThreshold, ColumnExtent? extent, byte kind = TopOfGround)
    {
        double ax = t.A.X, ay = t.A.Y, az = t.A.Z, bx = t.B.X, by = t.B.Y, bz = t.B.Z, cx = t.C.X, cy = t.C.Y, cz = t.C.Z;
        var minX = Math.Min(ax, Math.Min(bx, cx));
        var maxX = Math.Max(ax, Math.Max(bx, cx));
        var minZ = Math.Min(az, Math.Min(bz, cz));
        var maxZ = Math.Max(az, Math.Max(bz, cz));
        var minY = Math.Min(ay, Math.Min(by, cy));
        var maxY = Math.Max(ay, Math.Max(by, cy));
        // Cells from the grid's corner (whole numbers of cells from the world's origin, minus the grid's origin).
        var z0 = (int)Math.Floor(minZ * ics) - OriginZ;
        var z1 = (int)Math.Floor(maxZ * ics) - OriginZ;
        var x0Tri = (int)Math.Floor(minX * ics) - OriginX;
        var x1Tri = (int)Math.Floor(maxX * ics) - OriginX;
        if (z1 < 0 || z0 >= Height || x1Tri < 0 || x0Tri >= Width) return;
        if (extent == null && (maxY * ich < BaseY || minY * ich > BaseY + (double)MaxHeight))
        {
            Clipped++;
            return;
        }
        z0 = Math.Clamp(z0, -1, Height - 1);
        z1 = Math.Clamp(z1, 0, Height - 1);

        // Four polygons of up to seven corners: what is left of the triangle, the current row, the current cell, and
        // what is left of the row.
        Span<double> buf = stackalloc double[7 * 3 * 4];
        int rest = 0, row = 21, cell = 42, rowRest = 63;
        buf[0] = ax; buf[1] = ay; buf[2] = az;
        buf[3] = bx; buf[4] = by; buf[5] = bz;
        buf[6] = cx; buf[7] = cy; buf[8] = cz;
        var restCount = 3;
        for (var z = z0; z <= z1; z++)
        {
            var line = (OriginZ + z + 1) / ics;
            Divide(buf, rest, restCount, row, out var rowCount, cell, out restCount, line, 2);
            (rest, cell) = (cell, rest);
            if (rowCount < 3 || z < 0) continue;

            double rowMinX = buf[row], rowMaxX = buf[row];
            for (var i = 1; i < rowCount; i++)
            {
                var vx = buf[row + i * 3];
                if (vx < rowMinX) rowMinX = vx;
                if (vx > rowMaxX) rowMaxX = vx;
            }
            var x0 = (int)Math.Floor(rowMinX * ics) - OriginX;
            var x1 = (int)Math.Floor(rowMaxX * ics) - OriginX;
            if (x1 < 0 || x0 >= Width) continue;
            x0 = Math.Clamp(x0, -1, Width - 1);
            x1 = Math.Clamp(x1, 0, Width - 1);

            var left = rowCount;
            for (var x = x0; x <= x1; x++)
            {
                var columnLine = (OriginX + x + 1) / ics;
                Divide(buf, row, left, cell, out var cellCount, rowRest, out left, columnLine, 0);
                (row, rowRest) = (rowRest, row);
                if (cellCount < 3 || x < 0) continue;

                double low = buf[cell + 1], high = buf[cell + 1];
                for (var i = 1; i < cellCount; i++)
                {
                    var vy = buf[cell + i * 3 + 1];
                    if (vy < low) low = vy;
                    if (vy > high) high = vy;
                }
                // Recast's rule: a span is the cells from the one holding its bottom to the one above its top, at
                // least one cell high, and kept within the grid. Real geometry that reaches past it is counted; a
                // closed shape's side is only widening its fill, and a fill reaching past the grid is simply cut
                // there (the column is solid from the grid's bottom, which loses nothing one could stand on).
                var floorCell = (int)Math.Floor(low * ich) - BaseY;
                var topCell = (int)Math.Ceiling(high * ich) - BaseY;
                if (extent != null)
                {
                    var fillBottom = Math.Clamp(floorCell, 0, MaxHeight - 1);
                    extent.Widen(x, z, fillBottom, Math.Clamp(topCell, fillBottom + 1, MaxHeight));
                    continue;
                }
                if (high * ich < BaseY || low * ich > BaseY + (double)MaxHeight)
                {
                    Clipped++;
                    continue;
                }
                if (floorCell < 0 || topCell > MaxHeight) Clipped++;
                var bottom = Math.Clamp(floorCell, 0, MaxHeight);
                var top = Math.Clamp(topCell, bottom + 1, MaxHeight);
                Add(x, z, bottom, top, area, mergeThreshold, kind);
            }
        }
    }

    /// <summary>
    /// Cuts a convex polygon by the plane where coordinate <paramref name="axis"/> equals <paramref name="at"/>: the
    /// part below goes to <paramref name="below"/>, the part above to <paramref name="above"/> (DotRecast's
    /// <c>DividePoly</c>, in double precision).
    /// </summary>
    private static void Divide(Span<double> buf, int from, int count, int below, out int belowCount, int above, out int aboveCount, double at, int axis)
    {
        Span<double> delta = stackalloc double[12];
        for (var i = 0; i < count; i++) delta[i] = at - buf[from + i * 3 + axis];
        int m = 0, n = 0;
        for (int a = 0, b = count - 1; a < count; b = a, a++)
        {
            var same = (delta[a] >= 0) == (delta[b] >= 0);
            if (!same)
            {
                var s = delta[b] / (delta[b] - delta[a]);
                for (var k = 0; k < 3; k++)
                {
                    var v = buf[from + b * 3 + k] + (buf[from + a * 3 + k] - buf[from + b * 3 + k]) * s;
                    buf[below + m * 3 + k] = v;
                    buf[above + n * 3 + k] = v;
                }
                m++;
                n++;
                // The corner itself goes to its own side; one on the line was added just above.
                if (delta[a] > 0)
                {
                    Copy(buf, from + a * 3, below + m * 3);
                    m++;
                }
                else if (delta[a] < 0)
                {
                    Copy(buf, from + a * 3, above + n * 3);
                    n++;
                }
            }
            else
            {
                // A corner on the line goes to both sides.
                if (delta[a] >= 0)
                {
                    Copy(buf, from + a * 3, below + m * 3);
                    m++;
                    if (delta[a] != 0) continue;
                }
                Copy(buf, from + a * 3, above + n * 3);
                n++;
            }
        }
        belowCount = m;
        aboveCount = n;
    }

    private static void Copy(Span<double> buf, int from, int to)
    {
        buf[to] = buf[from];
        buf[to + 1] = buf[from + 1];
        buf[to + 2] = buf[from + 2];
    }

    // Recast's four directions: -X, +Z, +X, -Z.
    private static readonly int[] DirX = { -1, 0, 1, 0 };
    private static readonly int[] DirZ = { 0, 1, 0, -1 };

    /// <summary>
    /// A solid span within a step under a walkable one becomes walkable too (a kerb, the edge of a stair):
    /// Recast's <c>rcFilterLowHangingWalkableObstacles</c>.
    /// </summary>
    public void FilterLowHangingObstacles(int climb, int nullArea)
    {
        for (var c = 0; c < Width * Height; c++)
        {
            var previous = -1;
            var previousWalkable = false;
            var previousArea = nullArea;
            for (var s = heads[c]; s != -1; previous = s, s = spans[s].Next)
            {
                ref var span = ref spans[s];
                var walkable = span.Area != nullArea;
                if (!walkable && previousWalkable && span.Max - spans[previous].Max <= climb) span.Area = previousArea;
                previousWalkable = walkable;
                previousArea = span.Area;
            }
        }
    }

    /// <summary>
    /// A walkable span beside a drop of more than a step, or among neighbours further apart in height than a step, is
    /// not walked: Recast's <c>rcFilterLedgeSpans</c>. The grid's edge counts as a drop.
    /// </summary>
    public void FilterLedges(int walkableHeight, int climb, int nullArea)
    {
        for (var z = 0; z < Height; z++)
            for (var x = 0; x < Width; x++)
                for (var s = heads[x + z * Width]; s != -1; s = spans[s].Next)
                {
                    if (spans[s].Area == nullArea) continue;
                    var floor = spans[s].Max;
                    var ceiling = spans[s].Next != -1 ? spans[spans[s].Next].Min : MaxHeight;
                    var lowestDifference = MaxHeight;
                    int lowestTraversable = floor, highestTraversable = floor;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        int nx = x + DirX[dir], nz = z + DirZ[dir];
                        if (nx < 0 || nz < 0 || nx >= Width || nz >= Height)
                        {
                            lowestDifference = -climb - 1;
                            break;
                        }
                        var n = heads[nx + nz * Width];
                        var neighbourCeiling = n != -1 ? spans[n].Min : MaxHeight;
                        if (Math.Min(ceiling, neighbourCeiling) - floor >= walkableHeight)
                        {
                            lowestDifference = -climb - 1;
                            break;
                        }
                        for (; n != -1; n = spans[n].Next)
                        {
                            var neighbourFloor = spans[n].Max;
                            neighbourCeiling = spans[n].Next != -1 ? spans[spans[n].Next].Min : MaxHeight;
                            if (Math.Min(ceiling, neighbourCeiling) - Math.Max(floor, neighbourFloor) < walkableHeight) continue;
                            var difference = neighbourFloor - floor;
                            lowestDifference = Math.Min(lowestDifference, difference);
                            if (Math.Abs(difference) <= climb)
                            {
                                lowestTraversable = Math.Min(lowestTraversable, neighbourFloor);
                                highestTraversable = Math.Max(highestTraversable, neighbourFloor);
                            }
                            else if (difference < -climb) break;
                        }
                    }
                    if (lowestDifference < -climb || highestTraversable - lowestTraversable > climb) spans[s].Area = nullArea;
                }
    }

    /// <summary>A walkable span with less room above it than a character's height is not walked: Recast's <c>rcFilterWalkableLowHeightSpans</c>.</summary>
    public void FilterLowHeight(int walkableHeight, int nullArea)
    {
        for (var c = 0; c < Width * Height; c++)
            for (var s = heads[c]; s != -1; s = spans[s].Next)
            {
                var ceiling = spans[s].Next != -1 ? spans[spans[s].Next].Min : MaxHeight;
                if (ceiling - spans[s].Max < walkableHeight) spans[s].Area = nullArea;
            }
    }

    /// <summary>
    /// The open space above every walkable span, joined to its neighbours where a character fits through and the step
    /// is within the climb: Recast's compact height field (<c>rcBuildCompactHeightfield</c>), for the steps that follow.
    /// Its cell array is the grid's own, reused from tile to tile: the field is good until the grid's next
    /// <see cref="ToCompact"/>, which takes the cells back (sets them to null) so that a field kept too long fails
    /// at once instead of reading another tile's cells.
    /// </summary>
    /// <param name="top">The height of the field's top (Recast keeps it in the field's bounds).</param>
    /// <param name="placedClimb">The step onto a placed object's top (the higher of two floors decides); -1: the same as <paramref name="climb"/>.</param>
    public RcCompactHeightfield ToCompact(int walkableHeight, int climb, int borderCells, float top, int nullArea, int placedClimb = -1)
    {
        if (placedClimb < 0) placedClimb = climb;
        PlacedCuts = 0;
        CutCells?.Clear();
        var columns = Width * Height;
        // The field handed out last shares the cells: take them back so that nobody reads them after they change.
        if (handedOut != null) handedOut.cells = null!;
        if (cells.Length != columns) cells = new RcCompactCell[columns];
        var count = 0;
        for (var c = 0; c < columns; c++)
            for (var s = heads[c]; s != -1; s = spans[s].Next)
                if (spans[s].Area != nullArea) count++;
        if (openSpans.Length < count) openSpans = new OpenSpan[Math.Max(count, openSpans.Length * 2)];
        var areas = new int[count];

        var at = 0;
        for (var c = 0; c < columns; c++)
        {
            var first = at;
            for (var s = heads[c]; s != -1; s = spans[s].Next)
            {
                if (spans[s].Area == nullArea) continue;
                var bottom = spans[s].Max;
                var ceiling = spans[s].Next != -1 ? spans[spans[s].Next].Min : MaxHeight;
                openSpans[at] = new OpenSpan { Floor = Math.Clamp(bottom, 0, MaxHeight), Room = Math.Clamp(ceiling - bottom, 0, MaxHeight), Placed = spans[s].Top == TopOfSmall };
                areas[at] = spans[s].Area;
                at++;
            }
            // As Recast: a column with spans but none open keeps the running index (with no spans); an empty one stays at 0.
            cells[c] = heads[c] != -1 ? new RcCompactCell(first, at - first) : default;
        }

        const int maxLayers = RcRecast.RC_NOT_CONNECTED - 1;
        var maxLayer = 0;
        for (var z = 0; z < Height; z++)
            for (var x = 0; x < Width; x++)
            {
                var cell = cells[x + z * Width];
                for (int i = cell.index, ni = cell.index + cell.count; i < ni; i++)
                {
                    ref var span = ref openSpans[i];
                    span.Neighbours = 0;
                    for (var dir = 0; dir < 4; dir++)
                    {
                        SetCon(ref span, dir, RcRecast.RC_NOT_CONNECTED);
                        int nx = x + DirX[dir], nz = z + DirZ[dir];
                        if (nx < 0 || nz < 0 || nx >= Width || nz >= Height) continue;
                        var neighbour = cells[nx + nz * Width];
                        for (int k = neighbour.index, nk = neighbour.index + neighbour.count; k < nk; k++)
                        {
                            var other = openSpans[k];
                            var bottom = Math.Max(span.Floor, other.Floor);
                            var ceiling = Math.Min(span.Floor + span.Room, other.Floor + other.Room);
                            var step = other.Floor > span.Floor ? (other.Placed ? placedClimb : climb)
                                : other.Floor < span.Floor ? (span.Placed ? placedClimb : climb) : climb;
                            if (ceiling - bottom < walkableHeight || Math.Abs(other.Floor - span.Floor) > climb) continue;
                            if (Math.Abs(other.Floor - span.Floor) > step)
                            {
                                PlacedCuts++;
                                CutCells?.Add((x, z, Math.Max(span.Floor, other.Floor)));
                                continue;
                            }
                            var layer = k - neighbour.index;
                            if (layer > maxLayers)
                            {
                                maxLayer = Math.Max(maxLayer, layer);
                                continue;
                            }
                            SetCon(ref span, dir, layer);
                            break;
                        }
                    }
                }
            }
        if (maxLayer > maxLayers) throw new InvalidOperationException($"A column holds too many floors for Recast ({maxLayer}, at most {maxLayers}).");

        var compact = new RcCompactHeightfield
        {
            width = Width, height = Height, borderSize = borderCells, spanCount = count,
            walkableHeight = walkableHeight, walkableClimb = climb, maxRegions = 0,
            bmin = Min(), bmax = Max(top), cs = CellSize, ch = CellHeight,
            cells = cells, areas = areas, spans = new RcCompactSpan[count],
        };
        compact.bmax.Y += walkableHeight * CellHeight;
        for (var i = 0; i < count; i++)
        {
            spanMaker.y = openSpans[i].Floor;
            spanMaker.h = openSpans[i].Room;
            spanMaker.con = openSpans[i].Neighbours;
            spanMaker.reg = 0;
            compact.spans[i] = new RcCompactSpan(spanMaker);
        }
        handedOut = compact;
        return compact;
    }

    private static void SetCon(ref OpenSpan span, int dir, int layer)
    {
        var shift = dir * 6;
        span.Neighbours = (span.Neighbours & ~(0x3f << shift)) | ((layer & 0x3f) << shift);
    }

    private RcVec3f Min() => new((float)(OriginX / ics), (float)(BaseY / ich), (float)(OriginZ / ics));

    private RcVec3f Max(float top) => new((float)((OriginX + Width) / ics), top, (float)((OriginZ + Height) / ics));

    /// <summary>The spans as Recast's own height field, one object per span: for the bench, which compares with Recast's own steps.</summary>
    /// <param name="top">The height of the field's top (Recast keeps it in the field's bounds).</param>
    public RcHeightfield ToHeightfield(int borderCells, float top)
    {
        var field = new RcHeightfield(Width, Height, Min(), Max(top), CellSize, CellHeight, borderCells);
        for (var c = 0; c < Width * Height; c++)
        {
            RcSpan? last = null;
            for (var s = heads[c]; s != -1; s = spans[s].Next)
            {
                var o = new RcSpan();
                o.smin = spans[s].Min;
                o.smax = spans[s].Max;
                o.area = spans[s].Area;
                o.next = null;
                if (last == null) field.spans[c] = o;
                else last.next = o;
                last = o;
            }
        }
        return field;
    }
}

/// <summary>The low and high cell a closed shape reaches in each column of a grid, while it is cut in.</summary>
internal sealed class ColumnExtent
{
    private int[] low = Array.Empty<int>(), high = Array.Empty<int>();
    private readonly List<int> touched = new();
    private int width;

    public void Reset(int width, int height)
    {
        this.width = width;
        if (low.Length < width * height)
        {
            low = new int[width * height];
            high = new int[width * height];
            Array.Fill(low, int.MaxValue);
            Array.Fill(high, int.MinValue);
        }
        foreach (var c in touched)
        {
            low[c] = int.MaxValue;
            high[c] = int.MinValue;
        }
        touched.Clear();
    }

    public void Widen(int x, int z, int bottom, int top)
    {
        var c = x + z * width;
        if (low[c] == int.MaxValue) touched.Add(c);
        if (bottom < low[c]) low[c] = bottom;
        if (top > high[c]) high[c] = top;
    }

    /// <summary>Every column the shape reached, with its low and high cell.</summary>
    public IEnumerable<(int X, int Z, int Low, int High)> Columns()
    {
        foreach (var c in touched) yield return (c % width, c / width, low[c], high[c]);
    }
}
