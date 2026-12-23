using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// What the map holds straight above and below a goal no way was found to, in one line for the debug log: the flight map's free
/// stretches (air or water) and the zone's simple shapes standing over the spot. Written for gathering points on a lake bed: the test
/// bench dives to them, the game's own map has no water there (reports of 18 and 23 December 2026), and only the running game
/// knows which of the colliders it switches on and off are there.
/// </summary>
public static class GoalColumn
{
    /// <summary>At most this many shapes are named.</summary>
    public const int Most = 12;

    public static string Describe(AirMap? air, IReadOnlyList<LayoutPiece> pieces, Vector3 at)
    {
        var over = new List<(LayoutPiece Piece, Box3 Bounds)>();
        foreach (var piece in pieces)
        {
            // A collision file's extent isn't known without reading it; what it does shows in the flight map's stretches.
            if (LayoutShapes.Unit(piece.Shape) is not { } unit) continue;
            var b = Box3.Of(unit.Vertices, piece.World);
            if (at.X >= b.Min.X && at.X <= b.Max.X && at.Z >= b.Min.Z && at.Z <= b.Max.Z) over.Add((piece, b));
        }
        var shapes = over.OrderByDescending(o => o.Bounds.Max.Y).Take(Most).Select(o => string.Create(CultureInfo.InvariantCulture,
            $"{o.Piece.Origin} {o.Piece.Shape} {o.Piece.Key:X} {o.Bounds.Min.Y:0.0} to {o.Bounds.Max.Y:0.0} material {o.Piece.MaterialId:X}"));
        return string.Create(CultureInfo.InvariantCulture, $"over the goal ({at.X:0.0} {at.Y:0.0} {at.Z:0.0}): ") + Free(air, at)
            + "; simple shapes: " + (over.Count == 0 ? "none" : string.Join(", ", shapes)) + (over.Count > Most ? $" and {over.Count - Most} more" : "");
    }

    private static string Free(AirMap? air, Vector3 at)
    {
        if (air == null) return "no flight map";
        var column = air.ColumnAt(at.X, at.Z);
        if (column < 0) return "off the flight map";
        var free = new List<AirInterval>();
        air.Column(column % air.Size.X, column / air.Size.X, free);
        return free.Count == 0 ? "nothing free on the flight map" : "free " + string.Join(", ", free.Select(i => string.Create(CultureInfo.InvariantCulture,
            $"{(i.Medium == AirMedium.Water ? "water" : "air")} {i.Low:0.0} to {i.High:0.0} (region {i.Region})")));
    }
}
