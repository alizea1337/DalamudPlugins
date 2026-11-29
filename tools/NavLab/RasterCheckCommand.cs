using System.Diagnostics;
using System.Numerics;
using DotRecast.Core;
using DotRecast.Recast;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;

namespace NavLab;

/// <summary>Our span rasterizer against DotRecast's on the same triangles of real tiles: same cells, how fast, how much garbage.</summary>
public sealed class RasterCheckCommand : ICommand
{
    public string Name => "rastercheck";

    public string Help => "rastercheck <territory|list> [--tiles N] [--tile N] [stage options]\n"
        + "For --tiles tiles of each zone (60 unless given, spread over the zone), gathers the triangles the ground builder\n"
        + "would use and cuts them into cells twice: with DotRecast's rasterizer and with ours (SpanGrid), on the same grid\n"
        + "corner. Compares every column's spans (bottom, top, area), first the triangles alone, then with the simple shapes\n"
        + "filled, and explains each difference: a surface or corner on a cell boundary (within a thousandth of a cell),\n"
        + "where single and double precision round apart; the grid's first row or column, which DotRecast fills with the\n"
        + "part of a triangle outside the grid; or unexplained. Also prints the time and the managed memory allocated by\n"
        + "each. Run it pinned (--affinity FFFF) and alone for the times.";

    public int Run(string[] args, Bench bench)
    {
        GroundBench.Pin(args);
        if (args.Length == 0) throw new BenchException(Help.Split('\n')[0]);
        var wanted = (int?)GroundBench.Number(args, "--tiles") ?? 60;
        Console.WriteLine("zone\ttiles\ttriangles\tcolumns\tspans\tdiffer (triangles)\ton a boundary\tfirst row/col\tunexplained\tdiffer (filled)\tfill on a boundary\tfill unexplained\tDotRecast ms\tours ms\tspeed-up\tDotRecast fill ms\tour fill ms\tDotRecast MB\tours MB");
        long allDiffer = 0, allUnexplained = 0, allFillUnexplained = 0, allCompactDiffer = 0, allSide = 0, allFirst = 0, allHeight = 0, allOne = 0, allMore = 0;
        foreach (var zone in GroundBench.Zones(bench, args[0]))
        {
            var scene = GroundBench.Load(bench, zone, args);
            var settings = GroundBench.Settings(args);
            var all = GroundTileBuilder.TilesToBuild(scene, settings);
            var step = Math.Max(1, all.Count / wanted);
            var tiles = all.Where((_, i) => i % step == 0).Take(wanted).ToList();
            var builder = new GroundTileBuilder(settings);
            var context = new RcContext();
            long side = 0, compactSpans = 0, compactDiffer = 0, theirCompactBytes = 0, ourCompactBytes = 0;
            double theirCompactMs = 0, ourCompactMs = 0;
            long areaOnly = 0, oneCell = 0, moreCells = 0, triangles = 0, columns = 0, spans = 0, differ = 0, boundary = 0, firstRow = 0, unexplained = 0, fillDiffer = 0, fillBoundary = 0, fillUnexplained = 0;
            double theirMs = 0, ourMs = 0, theirFillMs = 0, ourFillMs = 0;
            long theirBytes = 0, ourBytes = 0;
            var examples = new List<string>();
            // Warm both up once so that neither pays for the first call.
            if (tiles.Count > 0)
            {
                var n0 = builder.Gather(scene, tiles[0]);
                builder.ResetGrid(tiles[0]);
                builder.Grid.Rasterize(builder.Verts, builder.Areas, n0, settings.WalkableClimbCells);
                var warm = builder.Grid.ToHeightfield(settings.BorderCells, builder.Highest + 1);
                RcRasterizations.RasterizeTriangles(context, builder.Verts, builder.Areas, n0, Empty(warm), settings.WalkableClimbCells);
            }
            foreach (var tile in tiles)
            {
                var n = builder.Gather(scene, tile);
                if (n == 0) continue;
                triangles += n;
                var grid = builder.Grid;

                // Ours, the triangles alone.
                builder.ResetGrid(tile);
                var bytes = GC.GetAllocatedBytesForCurrentThread();
                var watch = Stopwatch.StartNew();
                grid.Rasterize(builder.Verts, builder.Areas, n, settings.WalkableClimbCells);
                ourMs += watch.Elapsed.TotalMilliseconds;
                ourBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
                var ourField = grid.ToHeightfield(settings.BorderCells, builder.Highest + 1);
                var ours = Columns(ourField);

                // DotRecast's, on the same grid corner.
                var field = Empty(grid.ToHeightfield(settings.BorderCells, builder.Highest + 1));
                bytes = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                RcRasterizations.RasterizeTriangles(context, builder.Verts, builder.Areas, n, field, settings.WalkableClimbCells);
                theirMs += watch.Elapsed.TotalMilliseconds;
                theirBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
                var theirs = Columns(field);

                columns += field.width * field.height;
                spans += ours.Values.Sum(l => l.Count);
                foreach (var key in ours.Keys.Union(theirs.Keys))
                {
                    ours.TryGetValue(key, out var a);
                    theirs.TryGetValue(key, out var b);
                    if (Same(a, b)) continue;
                    differ++;
                    if (a != null && b != null && a.Count == b.Count)
                    {
                        var most = a.Zip(b).Max(p => Math.Max(Math.Abs(p.First.Item1 - p.Second.Item1), Math.Abs(p.First.Item2 - p.Second.Item2)));
                        if (most == 0) areaOnly++;
                        else if (most == 1) oneCell++;
                        else moreCells++;
                    }
                    else moreCells++;
                    if (key.X == 0 || key.Z == 0) { firstRow++; continue; }
                    var why = OnBoundary(builder.Verts, n, field, key.X, key.Z);
                    if (why == Why.Height) { boundary++; continue; }
                    if (why == Why.Side) { side++; continue; }
                    unexplained++;
                    if (examples.Count < 8) examples.Add($"  {zone.Territory} tile {tile} cell ({key.X}, {key.Z}): ours {Show(a)} DotRecast {Show(b)}");
                }

                // Then the simple shapes filled: ours from each shape's own surface, DotRecast's by intersecting the
                // closed shape with each cell.
                watch.Restart();
                builder.FillSolids(scene);
                ourFillMs += watch.Elapsed.TotalMilliseconds;
                var oursFilled = Columns(grid.ToHeightfield(settings.BorderCells, builder.Highest + 1));
                watch.Restart();
                DotRecastFill(scene, settings, field, context);
                theirFillMs += watch.Elapsed.TotalMilliseconds;
                var theirsFilled = Columns(field);
                foreach (var key in oursFilled.Keys.Union(theirsFilled.Keys))
                {
                    oursFilled.TryGetValue(key, out var a);
                    theirsFilled.TryGetValue(key, out var b);
                    if (Same(a, b)) continue;
                    ours.TryGetValue(key, out var a0);
                    theirs.TryGetValue(key, out var b0);
                    if (!Same(a0, b0)) continue; // already counted with the triangles
                    fillDiffer++;
                    if (FillOnBoundary(scene, settings, field, key.X, key.Z)) { fillBoundary++; continue; }
                    fillUnexplained++;
                    if (examples.Count < 16) examples.Add($"  {zone.Territory} tile {tile} filled cell ({key.X}, {key.Z}): ours {Show(a)} DotRecast {Show(b)}");
                }

                // The filters and the compact field, on the same spans (ours): integer sums, so they must agree exactly.
                var top = builder.Highest + 1;
                var copy = grid.ToHeightfield(settings.BorderCells, top);
                bytes = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                RcFilters.FilterLowHangingWalkableObstacles(context, settings.WalkableClimbCells, copy);
                RcFilters.FilterLedgeSpans(context, settings.WalkableHeightCells, settings.WalkableClimbCells, copy);
                RcFilters.FilterWalkableLowHeightSpans(context, settings.WalkableHeightCells, copy);
                var theirCompact = RcCompacts.BuildCompactHeightfield(context, settings.WalkableHeightCells, settings.WalkableClimbCells, copy);
                theirCompactMs += watch.Elapsed.TotalMilliseconds;
                theirCompactBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
                bytes = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                grid.FilterLowHangingObstacles(settings.WalkableClimbCells, RcRecast.RC_NULL_AREA);
                grid.FilterLedges(settings.WalkableHeightCells, settings.WalkableClimbCells, RcRecast.RC_NULL_AREA);
                grid.FilterLowHeight(settings.WalkableHeightCells, RcRecast.RC_NULL_AREA);
                var ourCompact = grid.ToCompact(settings.WalkableHeightCells, settings.WalkableClimbCells, settings.BorderCells, top, RcRecast.RC_NULL_AREA);
                ourCompactMs += watch.Elapsed.TotalMilliseconds;
                ourCompactBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
                compactSpans += ourCompact.spanCount;
                compactDiffer += CompareCompact(ourCompact, theirCompact, examples, $"{zone.Territory} tile {tile}");
            }
            allDiffer += differ;
            allUnexplained += unexplained;
            allFillUnexplained += fillUnexplained;
            Console.WriteLine(string.Join('\t', $"{zone.Territory} {zone.Name}", tiles.Count, triangles, columns, spans, differ, boundary, firstRow, unexplained,
                fillDiffer, fillBoundary, fillUnexplained, $"{theirMs:0}", $"{ourMs:0}", $"{theirMs / Math.Max(ourMs, 1e-9):0.00}x", $"{theirFillMs:0}", $"{ourFillMs:0}",
                Text.Mb(theirBytes), Text.Mb(ourBytes)));
            Console.WriteLine($"  of the columns that differ with the triangles: {oneCell} by one cell height, {areaOnly} in area only, {moreCells} by more or in the number of spans; "
                + $"reasons: {boundary} a piece's top or bottom on a cell height, {side} a corner or edge on the cell's own side, {firstRow} the grid's first row or column, {unexplained} not proven");
            allSide += side;
            allFirst += firstRow;
            allHeight += boundary;
            allOne += oneCell;
            allMore += moreCells;
            Console.WriteLine($"  filters and compact field on the same spans: {compactSpans} open spans, {compactDiffer} differences; DotRecast {theirCompactMs:0} ms {Text.Mb(theirCompactBytes)}, ours {ourCompactMs:0} ms {Text.Mb(ourCompactBytes)}");
            allCompactDiffer += compactDiffer;
            foreach (var e in examples) Console.WriteLine(e);
        }
        Console.WriteLine($"all: {allDiffer} columns differ ({allOne} by one cell height, {allMore} by more or in the number of spans): {allHeight} a top or bottom on a cell height, {allSide} a corner or edge on the cell's side, {allFirst} first row or column, {allUnexplained} not proven; {allFillUnexplained} not proven with the fill; {allCompactDiffer} differences in the filters and compact field");
        return 0;
    }

    /// <summary>Counts the cells and spans where two compact fields differ (they should not).</summary>
    private static long CompareCompact(RcCompactHeightfield ours, RcCompactHeightfield theirs, List<string> examples, string where)
    {
        if (ours.spanCount != theirs.spanCount || ours.width != theirs.width || ours.height != theirs.height)
        {
            examples.Add($"  {where}: compact fields of different sizes ({ours.spanCount} and {theirs.spanCount} spans)");
            return Math.Max(1, Math.Abs(ours.spanCount - theirs.spanCount));
        }
        long differ = 0;
        for (var c = 0; c < ours.width * ours.height; c++)
            if (ours.cells[c].index != theirs.cells[c].index || ours.cells[c].count != theirs.cells[c].count) differ++;
        for (var i = 0; i < ours.spanCount; i++)
        {
            var a = ours.spans[i];
            var b = theirs.spans[i];
            if (a.y != b.y || a.h != b.h || a.con != b.con || a.reg != b.reg || ours.areas[i] != theirs.areas[i])
            {
                differ++;
                if (examples.Count < 20) examples.Add($"  {where}: compact span {i} ours y{a.y} h{a.h} con{a.con:X} a{ours.areas[i]}, DotRecast y{b.y} h{b.h} con{b.con:X} a{theirs.areas[i]}");
            }
        }
        if (ours.bmin != theirs.bmin || ours.bmax != theirs.bmax) { differ++; examples.Add($"  {where}: bounds differ"); }
        return differ;
    }

    /// <summary>A field like <paramref name="like"/> with no spans.</summary>
    private static RcHeightfield Empty(RcHeightfield like) => new(like.width, like.height, like.bmin, like.bmax, like.cs, like.ch, like.borderSize);

    private static Dictionary<(int X, int Z), List<(int, int, int)>> Columns(RcHeightfield field)
    {
        var all = new Dictionary<(int, int), List<(int, int, int)>>();
        for (var z = 0; z < field.height; z++)
            for (var x = 0; x < field.width; x++)
            {
                var s = field.spans[x + z * field.width];
                if (s == null) continue;
                var list = new List<(int, int, int)>();
                for (; s != null; s = s.next) list.Add((s.smin, s.smax, s.area));
                all[(x, z)] = list;
            }
        return all;
    }

    private static bool Same(List<(int, int, int)>? a, List<(int, int, int)>? b)
        => (a == null || a.Count == 0) ? (b == null || b.Count == 0) : b != null && a.SequenceEqual(b);

    private static string Show(List<(int, int, int)>? l) => l == null ? "[]" : "[" + string.Join(" ", l.Select(s => $"{s.Item1}-{s.Item2}a{s.Item3}")) + "]";

    /// <summary>Why a column may round differently in single and double precision.</summary>
    internal enum Why { None, Height, Side }

    /// <summary>
    /// What makes a cell one where single and double precision may round apart, if anything, for the triangles that
    /// touch it: the top or bottom of a triangle's piece in the cell lying on a cell height (<see cref="Why.Height"/>),
    /// or a triangle's corner or edge lying on one of the cell's own four sides or through one of its corners
    /// (<see cref="Why.Side"/>); each within a thousandth of a cell. A corner on some other cell's line doesn't count.
    /// </summary>
    internal static Why OnBoundary(float[] verts, int count, RcHeightfield field, int x, int z)
    {
        double ich = 1f / field.ch;
        double x0 = field.bmin.X + x * (double)field.cs, z0 = field.bmin.Z + z * (double)field.cs;
        double x1 = x0 + field.cs, z1 = z0 + field.cs;
        const double near = 1e-3;
        var eps = near * field.cs;
        static bool Whole(double v) => Math.Abs(v - Math.Round(v)) < near;
        bool OnSide(double vx, double vz)
            => vx >= x0 - eps && vx <= x1 + eps && vz >= z0 - eps && vz <= z1 + eps
               && (Math.Abs(vx - x0) < eps || Math.Abs(vx - x1) < eps || Math.Abs(vz - z0) < eps || Math.Abs(vz - z1) < eps);
        var why = Why.None;
        for (var t = 0; t < count; t++)
        {
            double minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
            for (var k = 0; k < 3; k++)
            {
                minX = Math.Min(minX, verts[t * 9 + k * 3]); maxX = Math.Max(maxX, verts[t * 9 + k * 3]);
                minZ = Math.Min(minZ, verts[t * 9 + k * 3 + 2]); maxZ = Math.Max(maxZ, verts[t * 9 + k * 3 + 2]);
            }
            if (maxX < x0 - eps || minX > x1 + eps || maxZ < z0 - eps || minZ > z1 + eps) continue;
            var poly = Clip(verts, t, x0, z0, x1, z1);
            if (poly.Count >= 3 && (Whole(poly.Min(q => q.Y) * ich) || Whole(poly.Max(q => q.Y) * ich))) return Why.Height;
            for (var k = 0; k < 3 && why == Why.None; k++)
            {
                double px = verts[t * 9 + k * 3], pz = verts[t * 9 + k * 3 + 2];
                double qx = verts[t * 9 + (k + 1) % 3 * 3], qz = verts[t * 9 + (k + 1) % 3 * 3 + 2];
                // A corner on the cell's side, an edge along a side, or an edge through one of the cell's corners.
                if (OnSide(px, pz)) why = Why.Side;
                foreach (var line in new[] { x0, x1 })
                    if (Math.Abs(px - line) < eps && Math.Abs(qx - line) < eps && Math.Max(pz, qz) >= z0 && Math.Min(pz, qz) <= z1) why = Why.Side;
                foreach (var line in new[] { z0, z1 })
                    if (Math.Abs(pz - line) < eps && Math.Abs(qz - line) < eps && Math.Max(px, qx) >= x0 && Math.Min(px, qx) <= x1) why = Why.Side;
                foreach (var (cx, cz) in new[] { (x0, z0), (x0, z1), (x1, z0), (x1, z1) })
                    if (SegmentDistance(px, pz, qx, qz, cx, cz) < eps) why = Why.Side;
            }
        }
        return why;
    }

    private static double SegmentDistance(double px, double pz, double qx, double qz, double x, double z)
    {
        double dx = qx - px, dz = qz - pz, length = dx * dx + dz * dz;
        var t = length > 0 ? Math.Clamp(((x - px) * dx + (z - pz) * dz) / length, 0, 1) : 0;
        double ex = px + dx * t - x, ez = pz + dz * t - z;
        return Math.Sqrt(ex * ex + ez * ez);
    }

    /// <summary>A triangle clipped to a cell, in double precision.</summary>
    private static List<(double X, double Y, double Z)> Clip(float[] verts, int t, double x0, double z0, double x1, double z1)
    {
        var poly = new List<(double X, double Y, double Z)>();
        for (var k = 0; k < 3; k++) poly.Add((verts[t * 9 + k * 3], verts[t * 9 + k * 3 + 1], verts[t * 9 + k * 3 + 2]));
        poly = Cut(poly, p => p.X - x0);
        poly = Cut(poly, p => x1 - p.X);
        poly = Cut(poly, p => p.Z - z0);
        poly = Cut(poly, p => z1 - p.Z);
        return poly;
    }

    private static List<(double X, double Y, double Z)> Cut(List<(double X, double Y, double Z)> poly, Func<(double X, double Y, double Z), double> inside)
    {
        var result = new List<(double X, double Y, double Z)>();
        for (var i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            double da = inside(a), db = inside(b);
            if (da >= 0) result.Add(a);
            if ((da >= 0) != (db >= 0))
            {
                var s = da / (da - db);
                result.Add((a.X + (b.X - a.X) * s, a.Y + (b.Y - a.Y) * s, a.Z + (b.Z - a.Z) * s));
            }
        }
        return result;
    }

    /// <summary>The simple shapes of the tile filled the way the builder did before our rasterizer: DotRecast's convex fill.</summary>
    private static void DotRecastFill(ZoneScene scene, GroundSettings settings, RcHeightfield field, RcContext context)
    {
        foreach (var (at, mesh) in Shapes(scene, field))
        {
            var corners = new float[mesh.Vertices.Length * 3];
            for (var v = 0; v < mesh.Vertices.Length; v++)
            {
                var p = Vector3.Transform(mesh.Vertices[v], at.World);
                corners[v * 3] = p.X;
                corners[v * 3 + 1] = p.Y;
                corners[v * 3 + 2] = p.Z;
            }
            RcFilledVolumeRasterization.RasterizeConvex(field, corners, mesh.Indices, RcRecast.RC_NULL_AREA, settings.WalkableClimbCells, context);
        }
    }

    /// <summary>The filled shapes touching the field (solid, not water: the builder's rule).</summary>
    private static IEnumerable<(ColliderInstance At, ColliderMesh Mesh)> Shapes(ZoneScene scene, RcHeightfield field)
    {
        var hits = new List<int>();
        scene.InstancesTouching(new Box3(new Vector3(field.bmin.X, scene.Bounds.Min.Y - 1, field.bmin.Z), new Vector3(field.bmax.X, scene.Bounds.Max.Y + 1, field.bmax.Z)), hits);
        foreach (var i in hits)
        {
            var at = scene.Instances[i];
            var mesh = scene.Meshes[at.Mesh];
            if (mesh.Hash != UnitShapes.Box.Hash && mesh.Hash != UnitShapes.Cylinder.Hash && mesh.Hash != UnitShapes.Sphere.Hash) continue;
            var material = at.Material(mesh.Materials.Length > 0 ? mesh.Materials[0] : 0);
            var surface = Surfaces.Of(material, at.Origin);
            if ((material & (Surfaces.DiveRoof | Surfaces.DiveExit)) != 0 || (surface & (Surface.DiveWater | Surface.SolidWater)) != 0) continue;
            yield return (at, mesh);
        }
    }

    /// <summary>
    /// Whether a filled shape's surface touching the cell has a corner on a cell line or a top or bottom on a cell
    /// height there (the two fills are the same shape, rounded by different sums).
    /// </summary>
    private static bool FillOnBoundary(ZoneScene scene, GroundSettings settings, RcHeightfield field, int x, int z)
    {
        var verts = new List<float>();
        foreach (var (at, mesh) in Shapes(scene, field))
            for (var t = 0; t + 2 < mesh.Indices.Length; t += 3)
                for (var k = 0; k < 3; k++)
                {
                    var p = Vector3.Transform(mesh.Vertices[mesh.Indices[t + k]], at.World);
                    verts.Add(p.X); verts.Add(p.Y); verts.Add(p.Z);
                }
        return OnBoundary(verts.ToArray(), verts.Count / 9, field, x, z) != Why.None;
    }
}

/// <summary>Every triangle touching one cell of a tile, and the spans each gives with DotRecast's sums and with ours.</summary>
public sealed class RasterTraceCommand : ICommand
{
    public string Name => "rastertrace";

    public string Help => "rastertrace <territory> <tile x> <tile z> <cell x> <cell z>\n"
        + "For one cell of a tile's grid (cells counted from the grid's corner, border included, as rastercheck prints them):\n"
        + "each triangle that touches it, its corners, and the span it gives alone with DotRecast's rasterizer and with ours.";

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 5) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        var scene = GroundBench.Load(bench, zone, args);
        var settings = GroundBench.Settings(args);
        var tile = new TileCoord(int.Parse(args[1]), int.Parse(args[2]));
        int cx = int.Parse(args[3]), cz = int.Parse(args[4]);
        var builder = new GroundTileBuilder(settings);
        var n = builder.Gather(scene, tile);
        builder.ResetGrid(tile);
        var template = builder.Grid.ToHeightfield(settings.BorderCells, builder.Highest + 1);
        double x0 = template.bmin.X + cx * (double)template.cs, z0 = template.bmin.Z + cz * (double)template.cs;
        Console.WriteLine($"cell ({cx}, {cz}) of tile {tile}: x {x0:0.000000}..{x0 + template.cs:0.000000}, z {z0:0.000000}..{z0 + template.cs:0.000000}; grid bottom {template.bmin.Y:0.000000}");
        var context = new RcContext();
        var one = new float[9];
        for (var t = 0; t < n; t++)
        {
            Array.Copy(builder.Verts, t * 9, one, 0, 9);
            var theirs = new RcHeightfield(template.width, template.height, template.bmin, template.bmax, template.cs, template.ch, template.borderSize);
            RcRasterizations.RasterizeTriangles(context, one, new[] { builder.Areas[t] }, 1, theirs, settings.WalkableClimbCells);
            builder.ResetGrid(tile);
            builder.Grid.Rasterize(new SpanGrid.Corners(new Vector3(one[0], one[1], one[2]), new Vector3(one[3], one[4], one[5]), new Vector3(one[6], one[7], one[8])), builder.Areas[t], settings.WalkableClimbCells);
            var ours = builder.Grid.ToHeightfield(settings.BorderCells, builder.Highest + 1);
            var a = Span(theirs, cx, cz);
            var b = Span(ours, cx, cz);
            if (a == "-" && b == "-") continue;
            Console.WriteLine($"  triangle {t} area {builder.Areas[t]}: ({one[0]:0.000000}, {one[1]:0.000000}, {one[2]:0.000000}) ({one[3]:0.000000}, {one[4]:0.000000}, {one[5]:0.000000}) ({one[6]:0.000000}, {one[7]:0.000000}, {one[8]:0.000000})");
            Console.WriteLine($"    DotRecast {a}, ours {b}{(a == b ? "" : "   <- differ")}");
        }
        return 0;
    }

    private static string Span(RcHeightfield field, int x, int z)
    {
        var s = field.spans[x + z * field.width];
        if (s == null) return "-";
        var text = "";
        for (; s != null; s = s.next) text += $"[{s.smin}-{s.smax} a{s.area}]";
        return text;
    }
}
