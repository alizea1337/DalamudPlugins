using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Shortens the primary walk before scoring. A ground search pulls tight inside one polygon corridor. In Old Gridania
/// a lamp post blocked the first skip, but the road on its other side was open all the way to a later corner.
/// A clear shorter route is useful in exact mode too. Only the subsequent styling varies with the seed.
/// </summary>
/// <remarks>
/// On the planning thread, at most <see cref="MaxChecks"/> attempts per primary walk and one recheck per moved
/// shortcut on the chosen walk (at most another <see cref="MaxChecks"/>). Each can cost dozens of ground
/// queries (following the floor, measuring width and casting both sides), or several thousand in the worst case.
/// Keep the joins fixed through bows, then round them with both sides checked. Leave a varied end its own
/// approach for <see cref="EndSpot.Place"/>.
/// </remarks>
internal static class WalkShortcuts
{
    /// <summary>Skip at least two corners. Leave single bends to the arc pass. Look at most six stretches ahead.</summary>
    private const int MinSteps = 3, LookAhead = 6;

    /// <summary>Limit the expensive checks even on long, winding routes.</summary>
    private const int MaxChecks = 64;

    /// <summary>Only local detours up to this length and saving at least half a yalm are worth changing.</summary>
    private const float Reach = 48f, Saving = 0.5f;

    public static TripPlan Apply(ITripMaps maps, TripPlan plan, RouteKind kind, bool varyEnd, TripVariation variation, CancellationToken cancel)
    {
        // Only ordinary walks. Preserve alternative routes, crossings, run-ups, ledges and exact approaches.
        if (kind != RouteKind.Ground || plan.Through != null || variation.Through != null || plan.StuckYalms > 0
            || plan.Legs is not [{ Kind: LegKind.Walk, Crossing: null, Drop: < 0, Pinned.Count: 0 } leg]) return plan;
        var points = leg.Points;
        var furthest = points.Count - (varyEnd ? 2 : 1);
        if (furthest < MinSteps) return plan;
        Span<float> lengths = stackalloc float[LookAhead + 1];
        List<Vector3>? kept = null;
        List<int>? starts = null;
        var checks = 0;
        for (var i = 0; i < points.Count; i++)
        {
            kept?.Add(points[i]);
            if (i + MinSteps > furthest || checks >= MaxChecks) continue;
            cancel.ThrowIfCancellationRequested();
            var last = Math.Min(LookAhead, furthest - i);
            lengths[0] = 0;
            for (var step = 1; step <= last; step++)
                lengths[step] = lengths[step - 1] + Vector3.Distance(points[i + step - 1], points[i + step]);

            // Single bends are left to the arc pass. Only replace a run of corners.
            for (var step = last; step >= MinSteps && checks < MaxChecks; step--)
            {
                var j = i + step;
                var direct = Vector3.Distance(points[i], points[j]);
                if (lengths[step] > Reach || direct < WaypointTurns.LeastGroundStretch || lengths[step] - direct < Saving) continue;
                if (!GentleJoin(kept ?? points, kept == null ? i : kept.Count - 1, -1, points[j])
                    || !GentleJoin(points, j, 1, points[i])) continue;
                checks++;
                if (!Clear(maps, points[i], points[j])) continue;
                if (kept == null)
                {
                    kept = new List<Vector3>(points.Count);
                    starts = [];
                    for (var k = 0; k <= i; k++) kept.Add(points[k]);
                }
                starts!.Add(kept.Count - 1);
                i = j - 1;
                break;
            }
        }
        if (kept == null || starts == null) return plan;
        var pinned = new HashSet<int>();
        foreach (var i in starts)
        {
            pinned.Add(i);
            pinned.Add(i + 1);
        }
        return plan with { Legs = [leg with { Points = kept, Pinned = pinned, ShortcutStarts = starts }] };
    }

    // Let the walk leave the map edge if the new lines still fit. A moved corner can depend on its
    // neighbours. On failure spend only the remaining offset budget with both ends fixed.
    // The ordinary arc and bow passes keep the validated line.
    public static IReadOnlyList<Vector3> Offset(ITripMaps maps, TripLeg leg, WallOffsets offsets, CancellationToken cancel)
    {
        if (leg.ShortcutStarts == null) return offsets.Move(leg.Points, leg.Pinned);
        var moved = offsets.Move(leg.Points, TripLeg.NoPins);
        if (JoinsFit(leg, moved) && LinesFit()) return moved;
        var fixedEnds = offsets.Move(leg.Points, leg.Pinned);
        return JoinsFit(leg, fixedEnds) ? fixedEnds : leg.Points;

        bool LinesFit()
        {
            foreach (var i in leg.ShortcutStarts)
            {
                cancel.ThrowIfCancellationRequested();
                if (moved[i] == leg.Points[i] && moved[i + 1] == leg.Points[i + 1]) continue;
                if (!Clear(maps, moved[i], moved[i + 1])) return false;
            }
            return true;
        }
    }

    // Round the joins last, while the temporary pins still identify them. The untrimmed part of the
    // straight stays on its checked line. Each new chord needs room across its whole length, even
    // where the original corner was right against a wall. A failed arc leaves the join for steering.
    public static IReadOnlyList<Vector3> RoundJoins(ITripMaps maps, IReadOnlyList<Vector3> points, IReadOnlySet<int> joins,
        float radius, CancellationToken cancel)
    {
        var clearance = WallOffsets.LeastOffEdge(maps);
        return WaypointTurns.Round(points, flying: false, radius, ChordFits, joins.Contains, connects: maps.GroundTurnClear);

        bool ChordFits(Vector3 a, Vector3 b)
        {
            cancel.ThrowIfCancellationRequested();
            return maps.GroundTurnClear(a, b) && WideEnough(maps, a, b, SideRoom.LeftOf(b - a) * clearance, clearance);
        }
    }

    // A changed approach or neighbour can sharpen the turn even when both ends stayed put.
    public static bool JoinsFit(TripLeg leg, IReadOnlyList<Vector3> points)
    {
        if (leg.ShortcutStarts == null) return true;
        foreach (var i in leg.ShortcutStarts)
            if (!GentleJoin(points, i, -1, points[i + 1]) || !GentleJoin(points, i + 1, 1, points[i])) return false;
        return true;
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
        var horizontal = (along with { Y = 0 }).Length();
        if (horizontal < WaypointTurns.LeastGroundStretch) return false;
        var clearance = WallOffsets.LeastOffEdge(maps);
        var inset = along * MathF.Min(MaxInsetFraction, SideRoom.ProbeStep / horizontal);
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
        return WideEnough(maps, a, b, side, clearance)
            && EndClear(maps, from, a, side, arriving: false) && EndClear(maps, to, b, side, arriving: true);
    }

    private static bool WideEnough(ITripMaps maps, Vector3 a, Vector3 b, Vector3 side, float clearance)
        => maps.FreeWidth(a, b, clearance) is { } room && MathF.Min(room.Left, room.Right) >= clearance
            && maps.GroundTurnClear(a + side, b + side) && maps.GroundTurnClear(a - side, b - side);

    // Keep at least half the shortcut at full width, even on a short stretch between walls.
    private const float MaxInsetFraction = 0.25f;

    // A wall on one side must not hide a post on the other. On the wall side alone, ease out
    // from the corner with a quadratic taper (one quarter width halfway along). Cast both
    // pieces, including the one touching the corner, on the ground the walk actually follows.
    private static bool EndClear(ITripMaps maps, Vector3 corner, Vector3 inside, Vector3 side, bool arriving)
    {
        if (corner == inside) return true;
        // A ray can reach a polygon vertex that cannot start the reverse ray.
        bool Clear(Vector3 a, Vector3 b) => arriving ? maps.GroundTurnClear(b, a) : maps.GroundTurnClear(a, b);
        return SideClear(side) && SideClear(-side);

        bool SideClear(Vector3 offset)
        {
            if (Clear(corner, corner + offset))
                return Clear(corner + offset, inside + offset);
            const float halfWidthShare = 0.25f;
            var mid = (corner + inside) / 2;
            if (maps.GroundCurve(arriving ? [inside, mid, corner] : [corner, mid, inside], offset.Length() * halfWidthShare) is not { } floor)
                return false;
            var middle = floor[1] + offset * halfWidthShare;
            return Clear(corner, middle) && Clear(middle, inside + offset);
        }
    }
}
