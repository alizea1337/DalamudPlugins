using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>One search's snapshot of a zone's learned costs. Each record is indexed once, in a 32-yalm square.</summary>
public sealed class StuckRouteCosts : IStepCosts
{
    internal const float Radius = 2f;
    private const float PerFailure = 15f;
    private readonly record struct Evidence(StuckSpot Spot, Vector3 Direction, bool Repeated);
    private readonly Evidence[] all;
    private readonly Dictionary<(int X, int Z), Evidence[]> squares;

    public StuckRouteCosts(IReadOnlyList<StuckSpot> spots, long now)
    {
        all = spots.Select(s => new Evidence(s, Heading.Direction(s.Heading), s.Repeated(now))).ToArray();
        squares = all.GroupBy(e => (Cell(e.Spot.Position.X), Cell(e.Spot.Position.Z))).ToDictionary(g => g.Key, g => g.ToArray());
    }

    private static int Cell(float at) => (int)MathF.Floor(at / 32f);

    public float Extra(Vector3 from, Vector3 to) => Extra(from, to, 0, walked: true);

    /// <summary>A turn follows the floor's height. Check the horizontal footprint in the recorded direction.</summary>
    internal bool TurnCrossesCost(Vector3 from, Vector3 to)
    {
        var delta = new Vector3(to.X - from.X, 0, to.Z - from.Z);
        var lengthSq = delta.LengthSquared();
        foreach (var e in all) // At most 64 observations in a zone, checked on the planning worker.
            if (e.Spot.Count > 0 && Matches(e, new(from.X, e.Spot.Y, from.Z), delta, lengthSq, link: 0, walked: true)) return true;
        return false;
    }

    internal float Extra(Vector3 from, Vector3 to, uint link, bool walked)
    {
        if (all.Length == 0) return 0;
        var delta = to - from;
        var lengthSq = delta.LengthSquared();
        if (lengthSq <= 0) return 0;
        var cost = 0f;
        var x0 = Cell(Math.Min(from.X, to.X) - Radius);
        var x1 = Cell(Math.Max(from.X, to.X) + Radius);
        var z0 = Cell(Math.Min(from.Z, to.Z) - Radius);
        var z1 = Cell(Math.Max(from.Z, to.Z) + Radius);
        // A long edge (or link) can span many squares. Checking the zone's at most 64 records then bounds the work.
        if (link != 0 || all.Length <= 4 || (long)x1 - x0 > 2 || (long)z1 - z0 > 2)
            Add(all);
        else
            for (var x = x0; x <= x1; x++)
                for (var z = z0; z <= z1; z++)
                    if (squares.TryGetValue((x, z), out var nearby)) Add(nearby);
        return cost;

        void Add(Evidence[] records)
        {
            foreach (var e in records)
                if (Matches(e, from, delta, lengthSq, link, walked))
                    cost += PerFailure * Math.Clamp(e.Spot.Count, 0, 10);
        }
    }

    private static bool Matches(Evidence e, Vector3 from, Vector3 delta, float lengthSq, uint link, bool walked)
    {
        if (lengthSq <= 0 || Vector3.Dot(delta, e.Direction) <= 1e-5f) return false;
        if (e.Spot.Link != 0) return e.Spot.Link == link;
        return walked && Near(e.Spot.Position, from, delta, lengthSq);
    }

    internal static bool CrossesOnFoot(StuckSpot spot, Vector3 from, Vector3 to)
    {
        var delta = to - from;
        return spot.Link == 0 && Vector3.Dot(delta, Heading.Direction(spot.Heading)) > 1e-5f
            && Near(spot.Position, from, delta, delta.LengthSquared());
    }

    internal static bool Near(Vector3 spot, Vector3 from, Vector3 delta, float lengthSq)
    {
        if (lengthSq <= 0) return false;
        var offset = spot - from;
        var along = Math.Clamp(Vector3.Dot(offset, delta) / lengthSq, 0f, 1f);
        return (offset - along * delta).LengthSquared() <= Radius * Radius;
    }

    /// <summary>The recent failures the character would actually pass on the pulled path, in its direction of travel.</summary>
    internal List<StuckSpot> Crossings(GroundPath path)
    {
        var crossed = new List<StuckSpot>();
        foreach (var e in all)
        {
            if (!e.Repeated) continue;
            var nextLink = 0;
            for (var i = 0; i + 1 < path.Corners.Count; i++)
            {
                GroundCrossing? link = nextLink < path.Links.Count && path.Links[nextLink].Corner == i ? path.Links[nextLink++] : null;
                var from = path.Corners[i];
                var delta = path.Corners[i + 1] - from;
                if (!Matches(e, from, delta, delta.LengthSquared(), link?.Link ?? 0, link == null || link.Value.Kind == LinkKind.WalkOver)) continue;
                crossed.Add(e.Spot);
                break;
            }
        }
        return crossed;
    }
}
