using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

public sealed partial class Trip
{
    private bool mapChangedDuringTransfer;

    internal bool UsesChangedTile(IReadOnlyList<TileCoord> changes, GroundSettings settings, Vector3 here)
    {
        if (changes.Count == 0) return false;
        foreach (var tile in changes)
        {
            var (x, z, maxX, maxZ) = settings.TileArea(tile);
            var box = new Box3(new(x, float.MinValue, z), new(maxX, float.MaxValue, maxZ));
            for (var i = leg; i < legs.Count; i++)
            {
                var part = legs[i];
                if (part.Kind == LegKind.Link || part.Points.Count == 0) continue;
                var from = i == leg ? here : part.Points[0];
                var first = i == leg && follower != null && ReferenceEquals(follower.Points, part.Points) ? follower.Next : 0;
                if (i == leg && first == 0 && part.Kind == LegKind.Walk && part.Points.Count > 1) first = 1;
                for (var j = first; j < part.Points.Count; j++)
                {
                    if (box.IntersectsSegment(from, part.Points[j])) return true;
                    from = part.Points[j];
                }
            }
        }
        return false;
    }

    internal bool MapChanged(double now)
    {
        if (Over || Phase is TripPhase.Planning or TripPhase.Replanning) return false;
        if (Phase is TripPhase.Link or TripPhase.Land) mapChangedDuringTransfer = true;
        else if (!DeferForLanding(request)) ReplanAfterMapChange(now);
        return true;
    }

    private void ReplanAfterMapChange(double now)
    {
        Note = "The ground on the way changed. Finding a new way from here.";
        mapChangedDuringTransfer = false;
        Enter(TripPhase.Replanning, now);
        replanAsked = false;
    }
}
