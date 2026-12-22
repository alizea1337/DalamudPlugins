using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

public sealed partial class Trip
{
    private bool mapChangedDuringTransfer;
    // Only the latest planning task can deliver a result. A map change invalidates that request
    // even if its result arrives after the trip has started landing.
    private bool planPredatesMapChange;
    private int mapReplans;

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
        planPredatesMapChange = true;
        // Mid take-off hop: a way asked now would be worked out from the ground though the mount is lifting off; it is asked once it flies.
        if (Phase is TripPhase.Link or TripPhase.Land || DeferForLanding(request) || Phase == TripPhase.TakeOff && mountOrJumpPending)
            mapChangedDuringTransfer = true;
        else ReplanAfterMapChange(now);
        return true;
    }

    private void ReplanAfterMapChange(double now)
    {
        if (++mapReplans > 3)
        {
            Fail(L("The ground on the way kept changing."), retryable: true);
            return;
        }
        Note = L("The ground on the way changed. Finding a new way from here.");
        mapChangedDuringTransfer = false;
        Enter(TripPhase.Replanning, now);
    }
}
