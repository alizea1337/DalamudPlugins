using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

internal static class WalkShortcuts
{
    public static TripPlan Apply(ITripMaps maps, TripPlan plan, TripVariation variation, CancellationToken cancel)
    {
        // Only ordinary walks. Preserve alternative routes, crossings, run-ups, ledges and exact approaches.
        if (plan.Kind != RouteKind.Ground || variation.Through != null || plan.StuckYalms > 0
            || plan.Legs is not [{ Kind: LegKind.Walk, Drop: < 0, Pinned.Count: 0, Points.Count: >= 4 } leg]) return plan;

        var points = Shorten(maps, leg.Points, cancel);
        if (ReferenceEquals(points, leg.Points)) return plan;
        var walk = leg with { Points = points };
        if (plan.MountFirst && walk.Length < TripPlanner.RideFrom)
        {
            plan = plan with { MountFirst = false };
            walk = walk with { Turn = WaypointTurns.Radius((plan.Times ?? TripTimeModel.Starting).RunSpeed, flying: false) };
        }
        return plan.Reestimated([walk], candidateFollows: false);
    }

    // A ground search pulls tight inside one polygon corridor. A post can block the first skip
    // while the road on its other side is open all the way to a later corner.
    private static IReadOnlyList<Vector3> Shorten(ITripMaps maps, IReadOnlyList<Vector3> points, CancellationToken cancel)
    {
        const int lookAhead = 6, maxChecks = 64;
        const float reach = 48f, saving = 0.5f;
        Span<float> lengths = stackalloc float[lookAhead + 1];
        List<Vector3>? kept = null;
        var checks = 0;
        for (var i = 0; i < points.Count; i++)
        {
            kept?.Add(points[i]);
            if (i + 3 >= points.Count || checks >= maxChecks) continue;
            cancel.ThrowIfCancellationRequested();
            var last = Math.Min(lookAhead, points.Count - 1 - i);
            lengths[0] = 0;
            for (var step = 1; step <= last; step++)
                lengths[step] = lengths[step - 1] + Vector3.Distance(points[i + step - 1], points[i + step]);

            // Single bends are left to the arc pass. Only replace a run of corners.
            for (var step = last; step >= 3 && checks < maxChecks; step--)
            {
                var j = i + step;
                var direct = Vector3.Distance(points[i], points[j]);
                if (lengths[step] > reach || direct < WaypointTurns.LeastGroundStretch || lengths[step] - direct < saving) continue;
                if (!GentleJoin(kept ?? points, kept == null ? i : kept.Count - 1, -1, points[j])
                    || !GentleJoin(points, j, 1, points[i])) continue;
                checks++;
                if (!Clear(maps, points[i], points[j])) continue;
                if (kept == null)
                {
                    kept = new List<Vector3>(points.Count);
                    for (var k = 0; k <= i; k++) kept.Add(points[k]);
                }
                i = j - 1;
                break;
            }
        }
        return kept ?? points;
    }

    // Look outwards from either end. A short step into a sharp turn has no room for
    // an arc, so keep its run-up for the wall offset pass.
    private static bool GentleJoin(IReadOnlyList<Vector3> way, int at, int step, Vector3 other)
    {
        var next = at + step;
        if (next < 0 || next >= way.Count) return true;
        if (RiddenTurn.TurnAt(other, way[at], way[next]) > RiddenTurn.SharpCorner) return false;
        var beyond = next + step;
        return beyond < 0 || beyond >= way.Count || Vector3.Distance(way[at], way[next]) >= WaypointTurns.LeastGroundStretch
            || RiddenTurn.TurnAt(way[at], way[next], way[beyond]) <= RiddenTurn.SharpCorner;
    }

    private static bool Clear(ITripMaps maps, Vector3 from, Vector3 to)
    {
        if (!maps.GroundTurnClear(from, to)) return false;
        // Check the whole line and both sides in case a post falls between width probes.
        // Only ease in from an end already on a wall. Follow its floor over hills and hollows.
        var along = to - from;
        var across = (along with { Y = 0 }).Length();
        if (across < WaypointTurns.LeastGroundStretch) return false;
        var clearance = WallOffsets.LeastOffEdge(maps);
        var inset = along * MathF.Min(0.25f, SideRoom.ProbeStep / across);
        var a = from;
        var b = to;
        if (maps.WallDistance(from, clearance) is not { } start || maps.WallDistance(to, clearance) is not { } end) return false;
        if (start.Distance < clearance || end.Distance < clearance)
        {
            if (maps.GroundCurve([from, from + inset, to - inset, to], clearance) is not { } line) return false;
            if (start.Distance < clearance) a = line[1];
            if (end.Distance < clearance) b = line[2];
        }
        var side = SideRoom.LeftOf(along) * clearance;
        return maps.FreeWidth(a, b, clearance) is { } room && MathF.Min(room.Left, room.Right) >= clearance
            && maps.GroundTurnClear(a + side, b + side) && maps.GroundTurnClear(a - side, b - side);
    }
}
