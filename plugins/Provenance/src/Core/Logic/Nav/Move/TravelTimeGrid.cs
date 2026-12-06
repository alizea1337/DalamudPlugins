using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Builds one zone's part of the travel-time table (<see cref="ZoneTimeGrid"/>) from its whole ground map: one flood out from each
/// aetheryte over the ground (<see cref="GroundMap.CostsFrom(Vector3, float, float)"/>, the search's own costs: links and swimming
/// included), not a path search for each cell. A cell's time is the cheapest of the polygons in it: the cost into the polygon plus the
/// way across it to the cell's middle (or the polygon's nearest point to it), turned into seconds by the planner's time model with its
/// starting values (run under <see cref="TripPlanner.RideFrom"/>, mounted and ridden beyond: <see cref="TravelTimes.Straight"/>).
/// With flying, a cell's time is the quicker of that and a straight flight from the aetheryte (with mounting, the take-off and the
/// landing), over any ground at all, joined on foot or not. The plugin's measured speeds don't come in here: the table is the fallback
/// for a zone the character hasn't been in, where nothing is measured yet.
/// </summary>
public static class TravelTimeGrid
{
    /// <summary>
    /// The side of a cell, in yalms: riding across one takes under 1.5 seconds, well inside the 5 seconds within which the teleport choice
    /// takes the cheaper aetheryte, and a cell rarely holds ground on both sides of a wall. A zone 2,000 yalms across is about 16,000 cells,
    /// 32 kilobytes a layer, packed to a few kilobytes (neighbouring cells differ little): the whole table stays under a megabyte or so.
    /// </summary>
    public const float CellSize = 16f;

    /// <summary>An aetheryte's ground point is put on the map within this across and this up or down.</summary>
    private const float SnapAcross = 6f, SnapRise = 8f;

    /// <summary>
    /// The zone's grid over all its ground, with times from each aetheryte that stands on it; <paramref name="left"/> hears of each
    /// aetheryte left out and why. Null where the map has no ground or no aetheryte has times.
    /// </summary>
    /// <param name="aetherytes">Each aetheryte's id and the ground a teleport puts the character on beside it.</param>
    /// <param name="flying">The zone has flying: a second layer of times with flights.</param>
    public static ZoneTimeGrid? Build(GroundMap map, uint territory, IReadOnlyList<(uint Id, Vector3 From)> aetherytes, bool flying,
        Action<uint, string>? left = null, float cellSize = CellSize, TripTimeModel? times = null)
    {
        var model = times ?? TripTimeModel.Starting;
        var ground = map.Footprints();
        if (ground.Count == 0) return null;
        var low = new Vector2(float.MaxValue);
        var high = new Vector2(float.MinValue);
        foreach (var p in ground)
        {
            low = Vector2.Min(low, p.Low);
            high = Vector2.Max(high, p.High);
        }
        var origin = new Vector2(MathF.Floor(low.X / cellSize), MathF.Floor(low.Y / cellSize)) * cellSize;
        var columns = Math.Max(1, (int)MathF.Ceiling((high.X - origin.X) / cellSize + 1e-3f));
        var rows = Math.Max(1, (int)MathF.Ceiling((high.Y - origin.Y) / cellSize + 1e-3f));
        var grid = new Grid(origin, cellSize, columns, rows);

        var made = new List<ZoneTimeGrid.AetheryteTimes>();
        foreach (var (id, from) in aetherytes)
        {
            if (map.CostsFrom(from, SnapAcross, SnapRise) is not { Count: > 0 } flood)
            {
                left?.Invoke(id, "its ground isn't on the map");
                continue;
            }
            var walked = grid.Fill(flood, (cost, at, point) => TravelTimes.Straight(cost + Vector2.Distance(Flat(at), point), model, mayFly: false));
            ushort[]? flown = null;
            if (flying)
            {
                var start = Flat(from);
                flown = grid.Fill(ground, (_, _, point) => TravelTimes.Straight(Vector2.Distance(start, point), model, mayFly: true));
                for (var i = 0; i < flown.Length; i++) flown[i] = Math.Min(flown[i], walked[i]);
            }
            made.Add(new ZoneTimeGrid.AetheryteTimes(id, from, walked, flown));
        }
        return made.Count == 0 ? null : new ZoneTimeGrid(territory, origin, cellSize, columns, rows, flying, made);
    }

    private static Vector2 Flat(Vector3 v) => new(v.X, v.Z);

    private sealed record Grid(Vector2 Origin, float Size, int Columns, int Rows)
    {
        /// <summary>
        /// Each cell the polygons' bounds touch gets the least of <paramref name="seconds"/> (from a polygon's cost, its entry and the point
        /// of its bounds nearest the cell's middle), in the table's steps; cells no polygon touches have none.
        /// </summary>
        public ushort[] Fill(IReadOnlyList<FloodPolygon> polygons, Func<float, Vector3, Vector2, float> seconds)
        {
            var cells = new ushort[Columns * Rows];
            Array.Fill(cells, ZoneTimeGrid.None);
            foreach (var p in polygons)
            {
                int x0 = Cell(p.Low.X, Origin.X, Columns), x1 = Cell(p.High.X, Origin.X, Columns);
                int z0 = Cell(p.Low.Y, Origin.Y, Rows), z1 = Cell(p.High.Y, Origin.Y, Rows);
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                    {
                        var middle = Origin + new Vector2(x + 0.5f, z + 0.5f) * Size;
                        var point = Vector2.Clamp(middle, p.Low, p.High);
                        var steps = ZoneTimeGrid.Steps(seconds(p.Cost, p.Entry, point));
                        var i = z * Columns + x;
                        if (steps < cells[i]) cells[i] = steps;
                    }
            }
            return cells;
        }

        private int Cell(float at, float origin, int count) => Math.Clamp((int)MathF.Floor((at - origin) / Size), 0, count - 1);
    }
}
