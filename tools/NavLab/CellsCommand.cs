using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;

namespace NavLab;

/// <summary>Which step of the ground map's build takes each cell away: to find why ground is cut where it is.</summary>
public sealed class CellsCommand : ICommand
{
    public string Name => "cells";

    public string Help => "cells <territory> <x0> <z0> <x1> <z1> <out.png> [--y H] [--px N] [--radius R] [--climb C] [stage options]\n"
        + "Builds the tiles over the area as the map does, step by step, and draws one square of N pixels (4 unless\n"
        + "given) per cell, north at the top, for the span nearest height H (the highest walkable one unless given):\n"
        + "black nothing, grey solid but never walkable (steep, a wall, barred), red taken by the ledge filter (a drop\n"
        + "beside it of more than the climb), orange too little room above, blue worn away by the character's width,\n"
        + "green walkable at the end; lighter the higher. Prints how many cells each step took.";

    private const byte None = 0, Solid = 1, Ledge = 2, Low = 3, Eroded = 4, Walk = 5;

    public int Run(string[] args, Bench bench)
    {
        if (args.Length < 6) throw new BenchException(Help.Split('\n')[0]);
        var zone = bench.Need(args[0]);
        float F(int i) => float.Parse(args[i], CultureInfo.InvariantCulture);
        float x0 = MathF.Min(F(1), F(3)), z0 = MathF.Min(F(2), F(4)), x1 = MathF.Max(F(1), F(3)), z1 = MathF.Max(F(2), F(4));
        var near = GroundBench.Number(args, "--y");
        var px = (int?)GroundBench.Number(args, "--px") ?? 4;
        var atArg = Array.IndexOf(args, "--at");
        Vector2? probe = atArg >= 0 && atArg + 2 < args.Length ? new Vector2(F(atArg + 1), F(atArg + 2)) : null;
        var settings = GroundBench.Settings(args);
        var scene = GroundBench.Load(bench, zone, args);
        var s = settings;
        int cx0 = (int)MathF.Floor(x0 / s.CellSize), cz0 = (int)MathF.Floor(z0 / s.CellSize);
        int cx1 = (int)MathF.Ceiling(x1 / s.CellSize), cz1 = (int)MathF.Ceiling(z1 / s.CellSize);
        int w = cx1 - cx0, h = cz1 - cz0;
        var state = new byte[w * h];
        var height = new float[w * h];
        var tops = new float[w * h];
        var lo = s.TileOf(x0, z0);
        var hi = s.TileOf(x1, z1);
        var builder = new GroundTileBuilder(s);
        var counts = new int[6];
        for (var tz = lo.Z; tz <= hi.Z; tz++)
            for (var tx = lo.X; tx <= hi.X; tx++)
            {
                var tile = new TileCoord(tx, tz);
                var found = builder.Gather(scene, tile);
                if (found == 0) continue;
                builder.ResetGrid(tile);
                var grid = builder.Grid;
                grid.Rasterize(builder.Verts, builder.Areas, found, s.WalkableClimbCells);
                builder.FillSolids(scene);
                builder.DropGroundUnderWater();
                // Each span's fate, step by step; a cell shows the best fate among its spans near height H (within
                // three yalms; any height unless given).
                var spans = grid.Used;
                var startWalk = new bool[spans];
                var afterLedge = new bool[spans];
                var afterLow = new bool[spans];
                var startAreas = new int[spans];
                for (var i = 0; i < spans; i++) (startWalk[i], startAreas[i]) = (grid.Area(i) != 0, grid.Area(i));
                grid.FilterLowHangingObstacles(s.WalkableClimbCells, 0);
                grid.FilterLedges(s.WalkableHeightCells, s.WalkableClimbCells, 0);
                for (var i = 0; i < spans; i++) afterLedge[i] = grid.Area(i) != 0;
                grid.FilterLowHeight(s.WalkableHeightCells, 0);
                for (var i = 0; i < spans; i++) afterLow[i] = grid.Area(i) != 0;
                var compact = grid.ToCompact(s.WalkableHeightCells, s.WalkableClimbCells, s.BorderCells, builder.Highest + 1, 0);
                DotRecast.Recast.RcAreas.ErodeWalkableArea(new DotRecast.Core.RcContext(), s.WalkableRadiusCells, compact);
                if (probe is { } pr)
                {
                    int px0 = (int)MathF.Floor(pr.X / s.CellSize) - grid.OriginX, pz0 = (int)MathF.Floor(pr.Y / s.CellSize) - grid.OriginZ;
                    if (px0 >= s.BorderCells && pz0 >= s.BorderCells && px0 < grid.Width - s.BorderCells && pz0 < grid.Height - s.BorderCells)
                        foreach (var (dx, dz, label) in new[] { (0, 0, "here"), (-1, 0, "west"), (1, 0, "east"), (0, -1, "north"), (0, 1, "south") })
                        {
                            int x = px0 + dx, z = pz0 + dz;
                            var parts = new List<string>();
                            for (var span = grid.First(x, z); span != -1; span = grid.Next(span))
                                parts.Add($"[{(grid.BaseY + grid.Min(span)) * s.CellHeight:0.0}-{(grid.BaseY + grid.Max(span)) * s.CellHeight:0.0} area {startAreas[span]}{(startWalk[span] && !afterLedge[span] ? " ledge" : "")}{(afterLedge[span] && !afterLow[span] ? " low" : "")}]");
                            Console.WriteLine($"  {label,-5} ({(grid.OriginX + x) * s.CellSize:0.0}, {(grid.OriginZ + z) * s.CellSize:0.0}): {string.Join(" ", parts)}");
                        }
                }
                for (var z = 0; z < grid.Height; z++)
                    for (var x = 0; x < grid.Width; x++)
                    {
                        int wx = grid.OriginX + x - cx0, wz = grid.OriginZ + z - cz0;
                        if (wx < 0 || wz < 0 || wx >= w || wz >= h) continue;
                        // Only the tile's own cells, not its border.
                        if (x < s.BorderCells || z < s.BorderCells || x >= grid.Width - s.BorderCells || z >= grid.Height - s.BorderCells) continue;
                        var c = x + z * grid.Width;
                        byte best = None;
                        var top = float.NaN;
                        for (var span = grid.First(x, z); span != -1; span = grid.Next(span))
                        {
                            var y = (grid.BaseY + grid.Max(span)) * s.CellHeight;
                            if (near is { } wanted && MathF.Abs(y - wanted) > 3) continue;
                            byte st;
                            if (!startWalk[span] && !afterLedge[span]) st = Solid;
                            else if (!afterLedge[span]) st = Ledge;
                            else if (!afterLow[span]) st = Low;
                            else
                            {
                                st = Eroded;
                                var cell = compact.cells[c];
                                for (int i = cell.index, n = cell.index + cell.count; i < n; i++)
                                    if (compact.spans[i].y == grid.Max(span) && compact.areas[i] != 0) st = Walk;
                            }
                            if (st > best || (st == best && st != None)) (best, top) = (st, y);
                        }
                        var roof = float.NaN;
                        for (var span = grid.First(x, z); span != -1; span = grid.Next(span))
                        {
                            var y = (grid.BaseY + grid.Max(span)) * s.CellHeight;
                            if (near is { } wanted && y > wanted + 3) break;
                            roof = y;
                        }
                        tops[wx + wz * w] = roof;
                        state[wx + wz * w] = best;
                        height[wx + wz * w] = top;
                        counts[best]++;
                    }
            }
        if (probe is { } shown)
        {
            int sx = (int)MathF.Floor(shown.X / s.CellSize) - cx0, sz = (int)MathF.Floor(shown.Y / s.CellSize) - cz0;
            if (sx >= 0 && sz >= 0 && sx < w && sz < h)
                Console.WriteLine($"  drawn as {new[] { "nothing", "never walkable", "ledge", "too low", "worn away", "walkable" }[state[sx + sz * w]]} at {height[sx + sz * w]:0.0}, pixel ({sx * px}, {sz * px})");
        }
        var known = height.Where(v => !float.IsNaN(v)).OrderBy(v => v).ToArray();
        float low = known.Length > 0 ? known[(int)(known.Length * 0.02)] : 0, high = known.Length > 0 ? known[(int)(known.Length * 0.98)] : 1;
        var rgb = new byte[w * px * h * px * 3];
        for (var z = 0; z < h; z++)
            for (var x = 0; x < w; x++)
            {
                var i = x + z * w;
                var t = float.IsNaN(height[i]) ? 0 : Math.Clamp((height[i] - low) / MathF.Max(high - low, 0.01f), 0, 1);
                var light = 0.55f + 0.45f * t;
                var colour = state[i] switch
                {
                    Solid => new Vector3(0.45f),
                    Ledge => new Vector3(0.95f, 0.15f, 0.1f),
                    Low => new Vector3(1f, 0.6f, 0.1f),
                    Eroded => new Vector3(0.2f, 0.35f, 1f),
                    Walk => new Vector3(0.2f, 0.9f, 0.25f),
                    _ => Vector3.Zero,
                } * (state[i] == None ? 1 : light);
                for (var dz = 0; dz < px; dz++)
                    for (var dx = 0; dx < px; dx++)
                    {
                        // A thin dark line every yalm (5 cells) and a grey one at tile borders.
                        var line = (dx == 0 && (cx0 + x) % 5 == 0) || (dz == 0 && (cz0 + z) % 5 == 0);
                        var tileLine = (dx == 0 && (cx0 + x) % s.TileCells == 0) || (dz == 0 && (cz0 + z) % s.TileCells == 0);
                        var c = tileLine ? new Vector3(1f, 1f, 1f) : line ? colour * 0.75f : colour;
                        var at = ((z * px + dz) * w * px + x * px + dx) * 3;
                        rgb[at] = (byte)(Math.Clamp(c.X, 0, 1) * 255);
                        rgb[at + 1] = (byte)(Math.Clamp(c.Y, 0, 1) * 255);
                        rgb[at + 2] = (byte)(Math.Clamp(c.Z, 0, 1) * 255);
                    }
            }
        Png.Write(args[5], w * px, h * px, rgb);
        // A second picture: the highest solid surface (up to three yalms over H), grey by height, with a red line
        // wherever it rises or falls by more than the climb from the cell beside it.
        var known2 = tops.Where(v => !float.IsNaN(v)).OrderBy(v => v).ToArray();
        float lo2 = near is { } n2 ? n2 - 1.5f : known2.Length > 0 ? known2[(int)(known2.Length * 0.02)] : 0;
        float hi2 = near is { } n3 ? n3 + 3 : known2.Length > 0 ? known2[(int)(known2.Length * 0.98)] : 1;
        var grey = new byte[w * px * h * px * 3];
        for (var z = 0; z < h; z++)
            for (var x = 0; x < w; x++)
            {
                var v = tops[x + z * w];
                var g = float.IsNaN(v) ? 0f : 0.15f + 0.85f * Math.Clamp((v - lo2) / MathF.Max(hi2 - lo2, 0.01f), 0, 1);
                var step = !float.IsNaN(v) && ((x > 0 && MathF.Abs(tops[x - 1 + z * w] - v) > s.AgentClimb) || (z > 0 && MathF.Abs(tops[x + (z - 1) * w] - v) > s.AgentClimb));
                for (var dz = 0; dz < px; dz++)
                    for (var dx = 0; dx < px; dx++)
                    {
                        var at = ((z * px + dz) * w * px + x * px + dx) * 3;
                        var edge = step && (dx < 2 || dz < 2);
                        grey[at] = (byte)((edge ? 1f : g) * 255);
                        grey[at + 1] = (byte)((edge ? 0.1f : g) * 255);
                        grey[at + 2] = (byte)((edge ? 0.1f : g) * 255);
                    }
            }
        Png.Write(Path.ChangeExtension(args[5], null) + "-tops.png", w * px, h * px, grey);
        Console.WriteLine($"  tops {lo2:0.0} to {hi2:0.0} -> {Path.GetFullPath(Path.ChangeExtension(args[5], null) + "-tops.png")}");
        Console.WriteLine($"{zone.Territory} {zone.Name}: {w} x {h} cells; nothing {counts[None]}, never walkable {counts[Solid]}, ledge {counts[Ledge]}, too low {counts[Low]}, worn away {counts[Eroded]}, walkable {counts[Walk]}; heights {low:0.0} to {high:0.0} -> {Path.GetFullPath(args[5])}");
        return 0;
    }
}
