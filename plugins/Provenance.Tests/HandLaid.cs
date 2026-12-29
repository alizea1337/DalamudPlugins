using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Tests;

/// <summary>
/// A ground map of polygons written down in a test, flat unless told how high it lies: shapes the tile builder makes once in ten thousand edges, and ways one can work out on
/// paper. Corners lie on whole cells (0.2 yalms), against the clock with X to the right and Z up; each polygon within one tile.
/// </summary>
internal static class HandLaid
{
    public static GroundMap Map(params (float X, float Z)[][] polygons) => Map((_, _) => 0, polygons);

    /// <summary>Level ground and level water.</summary>
    public static GroundMap Map((float X, float Z)[][] dry, (float X, float Z)[][] water) => Map((_, _, _) => 0, dry.Length, [.. dry, .. water]);

    /// <param name="high">How high the ground lies at a corner, from its X and Z.</param>
    public static GroundMap Map(Func<float, float, float> high, params (float X, float Z)[][] polygons) => Map((_, x, z) => high(x, z), polygons);

    /// <param name="high">How high a polygon lies at a corner of it, from its place in the list and the corner's X and Z: two whose heights differ there aren't joined.</param>
    public static GroundMap Map(Func<int, float, float, float> high, params (float X, float Z)[][] polygons) => Map(high, polygons.Length, polygons);

    /// <param name="dry">How many of the polygons, from the first on, are dry; the others are water.</param>
    private static GroundMap Map(Func<int, float, float, float> high, int dry, (float X, float Z)[][] polygons)
    {
        var settings = GroundSettings.Game;
        var map = new GroundMap(settings) { WaySearch = WaySearch.Polyanya };
        var solid = polygons.Select((p, i) => (Water: i >= dry, Ring: p.Select(c => (c.X, High: high(i, c.X, c.Z), c.Z)).ToArray()));
        foreach (var tile in solid.GroupBy(p => settings.TileOf(p.Ring.Average(c => c.X), p.Ring.Average(c => c.Z))))
            map.Add(Tile(settings, tile.Key, tile.Select(p => p.Ring).ToList(), tile.Select(p => p.Water).ToList()));
        return map;
    }

    private static GroundTile Tile(GroundSettings s, TileCoord at, List<(float X, float High, float Z)[]> polygons, List<bool> water)
    {
        const int most = 6, none = 0xffff, border = 0x8000;
        var (left, low, _, _) = s.TileArea(at);
        var corners = polygons.SelectMany(p => p).Distinct().ToList();
        var cells = corners.Select(c => (X: (int)MathF.Round((c.X - left) / s.CellSize), Y: (int)MathF.Round(c.High / s.CellHeight), Z: (int)MathF.Round((c.Z - low) / s.CellSize))).ToList();
        // Recast goes with the clock seen so.
        var rings = polygons.Select(p => p.Reverse().Select(c => corners.IndexOf(c)).ToArray()).ToList();
        var table = Enumerable.Repeat(none, rings.Count * most * 2).ToArray();
        for (var p = 0; p < rings.Count; p++)
            for (var i = 0; i < rings[p].Length; i++)
            {
                var (a, b) = (rings[p][i], rings[p][(i + 1) % rings[p].Length]);
                var next = rings.FindIndex(r => Enumerable.Range(0, r.Length).Any(k => r[k] == b && r[(k + 1) % r.Length] == a));
                var side = cells[a].X == 0 && cells[b].X == 0 ? 0 : cells[a].Z == s.TileCells && cells[b].Z == s.TileCells ? 1
                    : cells[a].X == s.TileCells && cells[b].X == s.TileCells ? 2 : cells[a].Z == 0 && cells[b].Z == 0 ? 3 : -1;
                table[p * most * 2 + i] = a;
                table[p * most * 2 + most + i] = next >= 0 ? next : side >= 0 ? border | side : none;
            }
        var data = DtNavMeshBuilder.CreateNavMeshData(new DtNavMeshCreateParams
        {
            verts = cells.SelectMany(c => new[] { c.X, c.Y, c.Z }).ToArray(), vertCount = cells.Count, polys = table, polyCount = rings.Count, nvp = most,
            polyFlags = water.Select(w => (int)(w ? GroundFlags.Swim : GroundFlags.Walk)).ToArray(), polyAreas = water.Select(w => w ? GroundTileBuilder.DetourWater : GroundTileBuilder.DetourGround).ToArray(),
            tileX = at.X, tileZ = at.Z, bmin = new RcVec3f(left, 0, low), bmax = new RcVec3f(left + s.TileSize, 60, low + s.TileSize),
            walkableHeight = s.AgentHeight, walkableRadius = s.AgentRadius, walkableClimb = s.AgentClimb, cs = s.CellSize, ch = s.CellHeight, buildBvTree = true,
        });
        return new GroundTile(at, 1, data, 0);
    }
}
