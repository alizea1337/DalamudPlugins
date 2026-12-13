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
/// On the planning thread, at most <see cref="MaxChecks"/> attempts per primary walk and at most another
/// <see cref="MaxChecks"/> to recheck moved shortcuts on the chosen walk. Each can cost dozens of ground
/// queries (following the floor, measuring width and casting both sides), or several thousand in the worst case.
/// Keep the joins fixed through bows, then round them with both sides checked. Leave a varied end its own
/// approach for <see cref="EndSpot.Place"/>, reserving one check to the goal if no spot fits.
/// </remarks>
internal static class WalkShortcuts
{
    /// <summary>Skip at least two corners. Leave single bends to the arc pass. Look at most six stretches ahead.</summary>
    private const int MinSteps = 3, LookAhead = 6;

    /// <summary>Limit the expensive checks even on long, winding routes.</summary>
    private const int MaxChecks = 64;

    /// <summary>Only local detours up to this length and saving at least half a yalm are worth changing.</summary>
    private const float Reach = 48f, Saving = 0.5f;

    private readonly record struct Cut(int From, int To, float Saved)
    {
        public bool PaysFor(float seconds, float speed) => Saved >= Saving + seconds * speed;
    }

    public static TripPlan Apply(ITripMaps maps, TripPlan plan, RouteKind? kind, bool varyEnd, TripVariation variation, CancellationToken cancel,
        bool finishOnly = false, float? rideSpeed = null)
    {
        // Only ordinary walks. Preserve alternative routes, crossings, run-ups, ledges and exact approaches.
        if (variation.SkipShortcuts || kind != RouteKind.Ground || plan.Through != null || variation.Through != null || plan.StuckYalms > 0
            || plan.Legs is not [{ Kind: LegKind.Walk, Crossing: null, Drop: < 0 } leg]
            || leg.Pinned.Count > 0 && (!finishOnly || leg.ShortcutStarts == null)) return plan;
        var points = leg.Points;
        var furthest = points.Count - (varyEnd ? 2 : 1);
        if (furthest < MinSteps) return plan;
        Span<float> lengths = stackalloc float[LookAhead + 1];
        Span<Cut> cuts = rideSpeed.HasValue ? stackalloc Cut[MaxChecks] : [];
        var cutCount = 0;
        List<Vector3>? kept = null;
        List<int>? starts = null;
        var left = finishOnly ? 1 : varyEnd ? MaxChecks - 1 : MaxChecks;
        // After a failed draw only try a line to the goal. Keep the step out of every earlier shortcut.
        var first = finishOnly ? Math.Max(0, furthest - LookAhead) : 0;
        if (finishOnly && leg.ShortcutStarts is { Count: > 0 } earlier) first = Math.Max(first, earlier[^1] + 2);
        for (var i = first; i < points.Count; i++)
        {
            kept?.Add(points[i]);
            if (i + MinSteps > furthest || left == 0) continue;
            cancel.ThrowIfCancellationRequested();
            var last = Math.Min(LookAhead, furthest - i);
            lengths[0] = 0;
            for (var step = 1; step <= last; step++)
                lengths[step] = lengths[step - 1] + Vector3.Distance(points[i + step - 1], points[i + step]);

            // Single bends are left to the arc pass. Only replace a run of corners.
            var least = finishOnly ? last : MinSteps;
            for (var step = last; step >= least && left > 0; step--)
            {
                var j = i + step;
                var direct = Vector3.Distance(points[i], points[j]);
                if (lengths[step] > Reach || direct < WaypointTurns.LeastGroundStretch || lengths[step] - direct < Saving) continue;
                if (!GentleJoin(kept ?? points, kept == null ? i : kept.Count - 1, -1, points[j])
                    || !GentleJoin(points, j, 1, points[i])) continue;
                left--;
                var previous = kept == null ? i - 1 : kept.Count - 2;
                if (!Clear(maps, points[i], points[j], previous < 0 ? null : (kept ?? points)[previous],
                    j + 1 < points.Count ? points[j + 1] : null)) continue;
                if (j < points.Count - 1 && SkipsArrival(leg, i, j)) continue;
                if (kept == null)
                {
                    kept = new List<Vector3>(points.Count);
                    starts = leg.ShortcutStarts == null ? [] : [.. leg.ShortcutStarts];
                    for (var k = 0; k <= i; k++) kept.Add(points[k]);
                }
                starts!.Add(kept.Count - 1);
                if (rideSpeed.HasValue) cuts[cutCount++] = new(i, j, lengths[step] - direct);
                i = j - 1;
                break;
            }
        }
        if (kept == null || starts == null) return plan;
        var shortened = Shortened(leg, kept, starts);
        if (rideSpeed is not { } speed || plan.MountFirst && shortened.Length < TripPlanner.RideFrom)
            return plan with { Legs = [shortened] };

        Span<float> costs = stackalloc float[starts.Count];
        var delay = TurnSeconds(maps, shortened, costs, speed, cancel);
        if (cutCount == 1)
        {
            // The final pass can add just one line to the goal. Earlier turns are already paid for.
            if (!cuts[0].PaysFor(delay - leg.ShortcutTurnSeconds, speed)) return plan;
        }
        else if (!AllPay(cuts[..cutCount], costs, speed))
        {
            // Restoring a detour can change the next join and the available turn room.
            // Check the remaining shortcuts together once, then fall back to the original walk.
            cutCount = RestoreSlowCuts(maps, leg.Points, kept, starts, cuts[..cutCount], costs, speed);
            if (cutCount == 0) return plan;
            shortened = Shortened(leg, kept, starts);
            delay = TurnSeconds(maps, shortened, costs, speed, cancel);
            if (!AllPay(cuts[..cutCount], costs, speed)) return plan;
        }
        return plan with { Legs = [shortened with { ShortcutTurnSeconds = delay }] };
    }

    // On a way that doubles back the follower may already reach the end
    // beside an earlier stretch. Don't replace that stretch with a longer ride.
    private static bool SkipsArrival(TripLeg leg, int from, int to)
    {
        // A hill can put the goal on the walk even when it lies well above
        // the chord. When floors overlap, conservatively keep the old walk.
        var way = leg.Points;
        var goal = way[^1] with { Y = 0 };
        var a = way[from] with { Y = 0 };
        for (var i = from; i < to; i++)
        {
            var b = way[i + 1] with { Y = 0 };
            if (PathFollower.GroundStepNear(goal, a, b, Trip.EndArrive)) return true;
            // A rounded corner can pass nearer still. Like WaypointTurns, allow
            // for trimming at most half the shorter neighbouring stretch.
            if (i > from && leg.Turn > 0)
            {
                var half = .5f * MathF.Min(Vector3.Distance(way[i - 1], way[i]), Vector3.Distance(way[i], way[i + 1]));
                if (Vector3.Distance(goal, a) <= Trip.EndArrive + MathF.Min(leg.Turn, half)) return true;
            }
            a = b;
        }
        return false;
    }

    private static TripLeg Shortened(TripLeg leg, List<Vector3> kept, List<int> starts)
    {
        var pinned = new HashSet<int>();
        foreach (var i in starts)
        {
            pinned.Add(i);
            pinned.Add(i + 1);
        }
        return leg with { Points = kept, Pinned = pinned, ShortcutStarts = starts };
    }

    private static bool AllPay(ReadOnlySpan<Cut> cuts, ReadOnlySpan<float> costs, float speed)
    {
        for (var i = 0; i < cuts.Length; i++)
            if (!cuts[i].PaysFor(costs[i], speed)) return false;
        return true;
    }

    private static int RestoreSlowCuts(ITripMaps maps, IReadOnlyList<Vector3> points, List<Vector3> kept, List<int> starts,
        Span<Cut> cuts, ReadOnlySpan<float> costs, float speed)
    {
        kept.Clear();
        starts.Clear();
        var next = 0;
        for (var i = 0; i < cuts.Length; i++)
        {
            var cut = cuts[i];
            if (!cut.PaysFor(costs[i], speed)) continue;
            while (next < cut.From) kept.Add(points[next++]);
            cuts[starts.Count] = cut;
            starts.Add(kept.Count);
            kept.Add(points[cut.From]);
            next = cut.To;
        }
        while (next < points.Count) kept.Add(points[next++]);
        // Clear checked each exit against its original successor. An entrance may
        // have been checked against the end of another shortcut just removed.
        foreach (var i in starts)
        {
            if (!GentleEnds(kept, i)) return 0;
            if (i > 0 && !StepFits(maps, kept[i], kept[i - 1], entering: true)) return 0;
        }
        return starts.Count;
    }

    // At a tight join, a long stride can require slowing even before the first corner comes
    // within reach. The length estimate already pays for that distance at riding speed.
    private static float TurnSeconds(ITripMaps maps, TripLeg leg, Span<float> costs, float speed, CancellationToken cancel)
    {
        var starts = leg.ShortcutStarts!;
        costs.Clear();
        var seconds = 0f;
        var first = 0;
        foreach (var (k, canProbe) in JoinedBends(leg.Points, leg.Pinned))
        {
            cancel.ThrowIfCancellationRequested();
            if (canProbe && RiddenTurn.FitsMovingTurn(maps, leg.Points, k, speed)) continue;
            // A sharp first bend reserves a full late stride before the turn and
            // the follower has to reach the tighter corridor before passing it.
            var p = leg.Points;
            var sharp = RiddenTurn.TurnAt(p[k.First - 1], p[k.First], p[k.First + 1]) > RiddenTurn.SharpCorner;
            var stride = speed * (sharp ? Trip.LateStrideSeconds : (float)Trip.LongestRidingFrame);
            var reach = sharp ? Trip.CreepCorridor : PathFollower.DefaultReach;
            var approach = MathF.Max(0, stride - Trip.CreepCorridor - reach);
            // At riding speeds up to 20 y/s, a full reach per step also covers
            // braking earlier for a late stride across a shorter, gentle step.
            var slow = approach + (k.Last - k.First) * PathFollower.DefaultReach;
            // Estimate the turn in place at the ground steering rate. A creep asks the game to
            // face the exit, so the real completion time depends on how quickly the mount turns.
            var delay = k.Turn / SteerLimits.OnFoot.MaxTurn + slow / speed * (1f / Trip.CreepInput - 1);
            seconds += delay;
            // Charge only the shortcuts touching this bend. Two lines sharing one
            // turn share its cost, while the route pays for the turn only once.
            while (starts[first] + 1 < k.First) first++;
            var last = first;
            while (last + 1 < starts.Count && starts[last + 1] <= k.Last) last++;
            for (var i = first; i <= last; i++) costs[i] += delay / (last - first + 1);
        }
        return seconds;
    }

    // Let the walk leave the map edge if the new lines still fit. A moved corner can depend on its
    // neighbours. On failure reserve the usual fallback with both ends fixed first.
    // The ordinary arc and bow passes keep the validated line.
    public static IReadOnlyList<Vector3> Offset(ITripMaps maps, TripLeg leg, WallOffsets offsets, CancellationToken cancel)
    {
        if (leg.ShortcutStarts == null) return offsets.Move(leg.Points, leg.Pinned);
        var before = offsets.Remaining;
        var moved = offsets.Move(leg.Points, TripLeg.NoPins);
        if (JoinsFit(maps, leg, moved, cancel)) return moved;
        var needed = before - offsets.Remaining;
        var fixedEnds = offsets.Move(leg.Points, leg.Pinned);
        // A halved offset can clear the centre but lose one side. Spend only spare
        // checks on a wider retry. Every pass with the same pins tries the same
        // corners, so reserve a whole pass to keep later offsets intact.
        if (needed > 0 && offsets.Remaining >= needed && leg.ShortcutStarts.Count <= MaxChecks / 2)
        {
            cancel.ThrowIfCancellationRequested();
            var wider = offsets.Move(leg.Points, TripLeg.NoPins, leg.Pinned);
            foreach (var i in leg.Pinned)
            {
                if (wider[i] == moved[i] || wider[i] == leg.Points[i]) continue;
                if (JoinsFit(maps, leg, wider, cancel)) return wider;
                break;
            }
        }
        return JoinsFit(maps, leg, fixedEnds, cancel) ? fixedEnds : leg.Points;
    }

    // Keep the walk's own floor for stuck detection. The straight line between
    // the ends can be several yalms above a hollow or below the crest of a hill.
    // Width was checked earlier. Only the chosen stretches need these heights.
    public static List<(Vector3 From, Vector3 To)> FollowFloor(ITripMaps maps,
        IReadOnlyList<Vector3> points, IReadOnlyList<int> starts, CancellationToken cancel)
    {
        var lines = new List<(Vector3, Vector3)>(starts.Count);
        foreach (var i in starts)
        {
            cancel.ThrowIfCancellationRequested();
            var (from, to) = (points[i], points[i + 1]);
            // A dip between two 4-yalm samples can exceed FloorRise. Include
            // their midpoints too, keeping the whole query in one map read.
            var pieces = 2 * SideRoom.Probes(Vector3.Distance(from, to));
            var line = new Vector3[pieces + 1];
            for (var j = 0; j <= pieces; j++) line[j] = Vector3.Lerp(from, to, j / (float)pieces);
            if (maps.GroundCurve(line, 0) is { } placed)
                for (var j = 1; j < placed.Count; j++) lines.Add((placed[j - 1], placed[j]));
            else TraceFloor(maps, from, to, lines, cancel);
        }
        return lines;
    }

    // A curve check can reject a connection between samples on a walk already
    // cleared end to end. For snag detection only, follow the ground a half-yalm
    // at a time, keeping each probe near the last height even under a bridge.
    private static void TraceFloor(ITripMaps maps, Vector3 from, Vector3 to,
        List<(Vector3 From, Vector3 To)> lines, CancellationToken cancel)
    {
        const float step = .5f;
        var pieces = (int)MathF.Ceiling(Vector3.Distance(from, to) / step);
        // A gap can leave the last height too far from a slope. Try the
        // remaining stretch from the far end, at most once in each direction.
        var reached = Trace(from, to, pieces);
        if (reached < pieces) Trace(to, from, pieces - reached);

        int Trace(Vector3 start, Vector3 end, int stop)
        {
            var previous = start;
            var last = 0;
            var rise = 0f;
            for (var i = 1; i < stop; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var sample = Vector3.Lerp(start, end, i / (float)pieces);
                var steps = i - last;
                // After a gap only resume on the same connected floor.
                Vector3? Read(float height)
                {
                    if (maps.WallDistance(sample with { Y = height }, step) is not { } room) return null;
                    return steps == 1 || maps.GroundTurnClear(previous, room.At) ? room.At : null;
                }

                // Use the last rise as a search hint on a slope. Leave gaps
                // open even when the map confirms the floor beyond them.
                var floor = Read(previous.Y);
                if (floor == null && steps > 1 && rise != 0) floor = Read(previous.Y + rise * steps);
                if (floor is not { } here) continue;
                if (steps == 1) lines.Add((previous, here));
                rise = (here.Y - previous.Y) / steps;
                previous = here;
                last = i;
            }
            if (last != pieces - 1) return last;
            lines.Add((previous, end));
            return pieces;
        }
    }

    // Round the joins last, while the temporary pins still identify them. The untrimmed part of the
    // straight stays on its checked line. Each new chord needs room across its whole length, even
    // where the original corner was right against a wall. A failed arc leaves the join for steering.
    public static IReadOnlyList<Vector3> RoundJoins(ITripMaps maps, IReadOnlyList<Vector3> points, IReadOnlySet<int> joins,
        float radius, CancellationToken cancel, int[]? where, List<(Vector3 From, Vector3 To)> lines)
    {
        var clearance = WallOffsets.LeastOffEdge(maps);
        var bends = where != null ? RiddenBends(points, joins) : TripLeg.NoPins;
        return WaypointTurns.Round(points, flying: false, radius, ChordFits, c => joins.Contains(c) && !AtBend(bends, c),
            where: where, connects: maps.GroundTurnClear, keptChord: (from, to) => lines.Add((from, to)));

        bool ChordFits(Vector3 a, Vector3 b)
        {
            cancel.ThrowIfCancellationRequested();
            return maps.GroundTurnClear(a, b) && WideEnough(maps, a, b, SideRoom.LeftOf(b - a) * clearance, clearance);
        }
    }

    // Rounding just one end splits a turn the mount has to take as a whole.
    public static bool AtBend(IReadOnlySet<int> bends, int corner)
        => bends.Count > 0 && (bends.Contains(corner) || bends.Contains(corner + 1));

    // Follow the same groups as RiddenTurn.Room. Either end of a bevel can be the unrounded
    // join. Mark only the short stretches inside that turn, by the index of the bend they reach.
    public static IReadOnlySet<int> RiddenBends(IReadOnlyList<Vector3> points, IReadOnlySet<int> joins)
    {
        if (joins.Count == 0) return TripLeg.NoPins;
        HashSet<int>? bends = null;
        foreach (var (k, _) in JoinedBends(points, joins))
        {
            bends ??= [];
            for (var i = k.First + 1; i <= k.Last; i++) bends.Add(i);
        }
        return bends ?? TripLeg.NoPins;
    }

    private static IEnumerable<(TurnCorner Bend, bool CanProbe)> JoinedBends(IReadOnlyList<Vector3> points, IReadOnlySet<int> joins)
    {
        var next = 1;
        var budget = RiddenTurn.MostCorners;
        while (RiddenTurn.NextSharp(points, TripLeg.NoPins, ref next, ref budget) is { } sharp)
        {
            var k = sharp.Bend;
            if (k.First == k.Last) continue;
            var join = k.First;
            while (join <= k.Last && !joins.Contains(join)) join++;
            if (join <= k.Last) yield return sharp;
        }
    }

    // Offsets and a new end spot can change the step beside a shortcut even when both ends stayed put.
    public static bool JoinsFit(ITripMaps maps, TripLeg leg, IReadOnlyList<Vector3> points, CancellationToken cancel)
    {
        if (leg.ShortcutStarts == null) return true;
        foreach (var i in leg.ShortcutStarts)
        {
            cancel.ThrowIfCancellationRequested();
            if (!GentleEnds(points, i)) return false;
            if (Changed(i) || Changed(i + 1))
            {
                if (!Clear(maps, points[i], points[i + 1], i == 0 ? null : points[i - 1],
                    i + 2 < points.Count ? points[i + 2] : null)) return false;
            }
            else
            {
                if (i > 0 && Changed(i - 1) && !StepFits(maps, points[i], points[i - 1], entering: true)) return false;
                if (i + 2 < points.Count && Changed(i + 2) && !StepFits(maps, points[i + 1], points[i + 2], entering: false)) return false;
            }
        }
        return true;

        bool Changed(int at) => at >= leg.Points.Count || points[at] != leg.Points[at];
    }

    private static bool GentleEnds(IReadOnlyList<Vector3> way, int i)
        => GentleJoin(way, i, -1, way[i + 1]) && GentleJoin(way, i + 1, 1, way[i]);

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

    private static bool Clear(ITripMaps maps, Vector3 from, Vector3 to, Vector3? before, Vector3? after)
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
            if (before is { } p && !StepFits(maps, from, p, entering: true, start.Distance)) return false;
            if (after is { } q && !StepFits(maps, to, q, entering: false, end.Distance)) return false;
            if (maps.GroundCurve([from, from + inset, to - inset, to], clearance) is not { } line) return false;
            if (start.Distance < clearance) a = line[1];
            if (end.Distance < clearance) b = line[2];
        }
        var side = SideRoom.LeftOf(along) * clearance;
        return WideEnough(maps, a, b, side, clearance)
            && EndClear(maps, from, a, side, arriving: false) && EndClear(maps, to, b, side, arriving: true);
    }

    // A tapered end can pin an entire short step against the map edge where the original bend
    // would have moved away. Check its middle on its own floor, in walking order.
    private static bool StepFits(ITripMaps maps, Vector3 join, Vector3 neighbour, bool entering, float? distance = null)
    {
        if (((join - neighbour) with { Y = 0 }).Length() > SideRoom.ProbeStep) return true;
        var clearance = WallOffsets.LeastOffEdge(maps);
        if ((distance ?? maps.WallDistance(join, clearance)?.Distance) >= clearance) return true;
        var (start, end) = entering ? (neighbour, join) : (join, neighbour);
        return maps.GroundCurve([start, (start + end) / 2, end], clearance) != null;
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
