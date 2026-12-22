using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Builds one zone's part of the travel-time table (<see cref="ZoneTimeGrid"/>) from its whole ground map: one flood out from each
/// aetheryte over the ground (<see cref="GroundMap.CostsFrom(Vector3, float, float, IReadOnlyList{FloodLink})"/>, the search's own costs:
/// the map's links and swimming included, and the zone's lifts, ferries and shards as extra steps where they are handed in, see
/// <see cref="Build"/>), not a path search for each cell. A cell's time is the cheapest of the polygons in it: the cost into the polygon plus the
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
    /// <param name="links">
    /// The zone's links (the shipped table the planner uses, <see cref="ZoneLinks"/>): ground joined to an aetheryte only by a lift, a ferry
    /// or a shard gets the walk to the holder, the link's time (<see cref="TripTimeModel.Link"/>) and the walk after it, run on foot as the
    /// planner prices it (the trip doesn't mount again after a link). Only free links every character has are taken (<see cref="ForEveryone"/>).
    /// The flood weighs a link as the link search does (its time at running speed, in yalms), which may rank a link above a quicker ride;
    /// each cell takes the quicker of that flood and the ground's alone, so a link never makes a cell slower.
    /// </param>
    public static ZoneTimeGrid? Build(GroundMap map, uint territory, IReadOnlyList<(uint Id, Vector3 From)> aetherytes, bool flying,
        Action<uint, string>? left = null, float cellSize = CellSize, TripTimeModel? times = null, IReadOnlyList<NavLink>? links = null)
    {
        var model = times ?? TripTimeModel.Starting;
        var steps = (links ?? Array.Empty<NavLink>()).Where(ForEveryone)
            .Select(l => new FloodLink(l.From, l.To, model.LinkYalms(l), l.GoalInside)).ToList();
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
            var walked = grid.Fill(flood, (p, point) => Seconds(p, point, model));
            if (steps.Count > 0 && map.CostsFrom(from, SnapAcross, SnapRise, steps) is { Count: > 0 } linked)
            {
                var withLinks = grid.Fill(linked, (p, point) => Seconds(p, point, model));
                for (var i = 0; i < walked.Length; i++) walked[i] = Math.Min(walked[i], withLinks[i]);
            }
            ushort[]? flown = null;
            if (flying)
            {
                var start = Flat(from);
                // Do not price a short straight walk through a wall as a flight. Near the crystal
                // the walking layer already has the route round it.
                flown = grid.Fill(ground, (_, point) => model.MountSeconds + model.TakeOffSeconds
                    + model.LandSeconds + Vector2.Distance(start, point) / model.FlySpeed);
                for (var i = 0; i < flown.Length; i++) flown[i] = Math.Min(flown[i], walked[i]);
            }
            made.Add(new ZoneTimeGrid.AetheryteTimes(id, from, walked, flown));
        }
        return made.Count == 0 ? null : new ZoneTimeGrid(territory, origin, cellSize, columns, rows, flying, made);
    }

    private static Vector2 Flat(Vector3 v) => new(v.X, v.Z);

    /// <summary>
    /// A link the table may count on for any character and any trip: none that needs a quest done or a development grade reached, none with
    /// a fare (a trip for another plugin pays none), and no aethernet shard, a town's or a district's (each stop must have been attuned;
    /// the planner offers only those: <see cref="LinkOffer"/>). The planner leaves those out where they don't apply; the table is the same
    /// for all. The table's check can't see a change of this rule: rebuild the zones it touches (<c>navlab traveltable build</c>).
    /// </summary>
    public static bool ForEveryone(NavLink link)
        => link.Quests.Count == 0 && link.Grade == 0 && !link.Paid && link.Kind is not (LinkTableKind.Shard or LinkTableKind.HousingShard);

    /// <summary>
    /// The seconds to <paramref name="point"/> of a polygon the flood reached: the walk there (<see cref="TravelTimes.Straight"/>: run, or
    /// mounted and ridden from <see cref="TripPlanner.RideFrom"/>); with links on the way, the walk to the first link as that, and the rest
    /// (the links at their time in running yalms, the walks after them on foot) at running speed.
    /// </summary>
    private static float Seconds(FloodPolygon p, Vector2 point, TripTimeModel model)
    {
        var cost = p.Cost + Vector2.Distance(Flat(p.Entry), point);
        return p.BeforeLinks is { } before
            ? TravelTimes.Straight(before, model, mayFly: false) + (cost - before) / model.RunSpeed
            : TravelTimes.Straight(cost, model, mayFly: false);
    }

    internal sealed record Grid(Vector2 Origin, float Size, int Columns, int Rows)
    {
        /// <summary>
        /// Each cell a polygon reaches into gets the least of <paramref name="seconds"/> (from a polygon's cost, its entry and the polygon's
        /// point nearest the cell's middle), in the table's steps; cells no polygon reaches have none. A polygon with its corners known
        /// counts only where it really overlaps the cell, not its bounds: a long diagonal polygon would otherwise lend its time to cells
        /// across a wall.
        /// </summary>
        public ushort[] Fill(IReadOnlyList<FloodPolygon> polygons, Func<FloodPolygon, Vector2, float> seconds)
        {
            var cells = new ushort[Columns * Rows];
            Array.Fill(cells, ZoneTimeGrid.None);
            foreach (var p in polygons)
            {
                int x0 = Cell(p.Low.X, Origin.X, Columns), x1 = Cell(p.High.X, Origin.X, Columns);
                int z0 = Cell(p.Low.Y, Origin.Y, Rows), z1 = Cell(p.High.Y, Origin.Y, Rows);
                var corners = p.Corners is { Count: >= 3 } c ? c : null;
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                    {
                        var low = Origin + new Vector2(x, z) * Size;
                        if (corners != null && !Overlaps(corners, low, low + new Vector2(Size))) continue;
                        var middle = low + new Vector2(Size / 2);
                        var point = corners != null ? Nearest(corners, middle) : Vector2.Clamp(middle, p.Low, p.High);
                        var steps = ZoneTimeGrid.Steps(seconds(p, point));
                        var i = z * Columns + x;
                        if (steps < cells[i]) cells[i] = steps;
                    }
            }
            return cells;
        }

        private int Cell(float at, float origin, int count) => Math.Clamp((int)MathF.Floor((at - origin) / Size), 0, count - 1);

        /// <summary>
        /// Whether a convex polygon and a cell (its corners <paramref name="low"/> and <paramref name="high"/>) overlap by more than a touch:
        /// no edge of the polygon has the whole cell on its outside (the cell's own sides are the bounds, checked by the caller).
        /// </summary>
        private static bool Overlaps(IReadOnlyList<Vector2> corners, Vector2 low, Vector2 high)
        {
            var turn = Winding(corners);
            for (var i = 0; i < corners.Count; i++)
            {
                var (a, b) = (corners[i], corners[(i + 1) % corners.Count]);
                // The edge's inward normal; the cell's corner furthest along it.
                var inward = new Vector2(-(b.Y - a.Y), b.X - a.X) * turn;
                var furthest = new Vector2(inward.X >= 0 ? high.X : low.X, inward.Y >= 0 ? high.Y : low.Y);
                if (Vector2.Dot(furthest - a, inward) <= 0) return false;
            }
            return true;
        }

        /// <summary>+1 for corners counter-clockwise (X right, Z up), -1 for clockwise.</summary>
        private static float Winding(IReadOnlyList<Vector2> corners)
        {
            var area = 0f;
            for (var i = 0; i < corners.Count; i++)
            {
                var (a, b) = (corners[i], corners[(i + 1) % corners.Count]);
                area += a.X * b.Y - b.X * a.Y;
            }
            return area >= 0 ? 1 : -1;
        }

        /// <summary>The point of a convex polygon nearest <paramref name="to"/>: itself when inside, else the nearest point of an edge.</summary>
        private static Vector2 Nearest(IReadOnlyList<Vector2> corners, Vector2 to)
        {
            var turn = Winding(corners);
            var inside = true;
            var best = to;
            var bestDistance = float.MaxValue;
            for (var i = 0; i < corners.Count; i++)
            {
                var (a, b) = (corners[i], corners[(i + 1) % corners.Count]);
                var ab = b - a;
                if ((ab.X * (to.Y - a.Y) - ab.Y * (to.X - a.X)) * turn < 0) inside = false;
                var t = ab.LengthSquared() < 1e-8f ? 0 : Math.Clamp(Vector2.Dot(to - a, ab) / ab.LengthSquared(), 0f, 1f);
                var on = a + ab * t;
                var distance = Vector2.DistanceSquared(on, to);
                if (distance < bestDistance) (best, bestDistance) = (on, distance);
            }
            return inside ? to : best;
        }
    }
}
