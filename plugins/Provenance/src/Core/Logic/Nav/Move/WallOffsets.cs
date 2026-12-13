using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Keeps a walk's corners off the walls, the first step of the humanising pass. The ground search pulls a walk tight, so each
/// corner hugs the edge of walkable ground on the inside of its turn, 0.4 yalms from the real wall. Each corner moves out
/// along its bisector, away from the wall it wraps, until it is a random <see cref="Least"/> to <see cref="Most"/> yalms off
/// the real wall: never past the middle of the room on that side, so a passage too narrow for <see cref="Least"/> keeps its
/// corners. The moved corner must be on the ground that far from every wall, and both pieces of the walk to and from it must
/// be walkable (<see cref="ITripMaps.GroundPathClear"/>). A move that doesn't fit is halved up to <see cref="Halvings"/>
/// times while it still keeps <see cref="Least"/>. A wider retry at shortcut joins halves only the spare distance above that minimum.
/// </summary>
/// <remarks>
/// Every corner draws its distance from the trip's <see cref="TripStream.WallOffsets"/> stream at its own place
/// (<see cref="TripVariation.At"/>), moved or not, so the same seed always gives the same offsets, one corner's fate never
/// shifts another's, and a re-plan from further along the way gives the corners still ahead the offsets they had. Corners
/// close together that turn the same way (round one curved obstacle) keep the first one's distance, so the line round it isn't
/// jagged and still leaves room for arcs (<see cref="Together"/>). Exact mode makes none (the planner doesn't run this step
/// then). The real wall lies the map's own margin (<see cref="ITripMaps.WallMargin"/>) beyond the edge its answers measure to.
/// On the planning thread. A corner costs one look at its wall, two sideways rays and, per try, one look at the new spot's wall
/// and two rays for the pieces: 6 map questions when the first try fits, at most 15; at most <see cref="MostCorners"/> corners
/// of a plan are tried. Undoing a move can cost one more ray to the next moved point. Each such pair is separated at most once.
/// </remarks>
internal sealed class WallOffsets(ITripMaps maps, TripVariation variation)
{
    /// <summary>A moved corner keeps between these many yalms off the real wall (the owner's 0.8 to 2; people keep 0.4 to 1).</summary>
    public const float Least = 0.8f, Most = 2.0f;

    /// <summary>
    /// The least a moved corner (and its arc) keeps off the edge of <paramref name="maps"/>' ground: <see cref="Least"/> off the
    /// real wall, which lies the map's own margin beyond its edge.
    /// </summary>
    public static float LeastOffEdge(ITripMaps maps) => Least - maps.WallMargin;

    private readonly float margin = maps.WallMargin;

    /// <summary>A move that doesn't fit is halved at most this many times.</summary>
    public const int Halvings = 3;

    /// <summary>At most this many corners of one plan are tried (the rest stay), so a long winding walk can't eat the plan's time.</summary>
    public const int MostCorners = 64;

    /// <summary>
    /// A corner whose two directions add up to less than this turns by under about 4 degrees: it has no inside to move away from.
    /// </summary>
    private const float Straight = 0.07f;

    /// <summary>The room on the open side is looked for this far: enough to fit <see cref="Most"/> with as much again beyond.</summary>
    private const float Reach = 4f;

    /// <summary>A probe across a corner is this long (one ray each way from its middle).</summary>
    private const float ProbeHalf = 0.05f;

    /// <summary>
    /// The probe's middle lies this far from the corner towards the open side: a ray starting exactly on a vertex of the map
    /// can stop at once (no room), which would leave the corner where it is for no reason.
    /// </summary>
    private const float ProbeInset = 0.05f;

    /// <summary>Rounding allowed on the far end of the range.</summary>
    private const float Slack = 0.05f;

    /// <summary>Corners at most this far apart that turn the same way share one distance off the wall (one curved obstacle).</summary>
    public const float Together = 4f;

    /// <summary>
    /// Use the mounted steering's sharp-turn threshold as a shape limit for all ground walks.
    /// A short sideways step is visible on foot too. Flights never use wall offsets.
    /// </summary>
    private static readonly float SharpCosine = MathF.Cos(RiddenTurn.SharpCorner);

    private int tried;

    /// <summary>Corner checks left for this plan, shared by all offset attempts.</summary>
    public int Remaining => MostCorners - tried;

    /// <summary>
    /// A walk's points with its inner corners moved off the walls where they fit; the first and last point and
    /// <paramref name="pinned"/> (by index) stay. The same list when nothing moved.
    /// </summary>
    public IReadOnlyList<Vector3> Move(IReadOnlyList<Vector3> points, IReadOnlySet<int> pinned, IReadOnlySet<int>? shortcutJoins = null)
    {
        List<Vector3>? moved = null;
        var shared = 0f;
        for (var i = 1; i < points.Count - 1; i++)
        {
            // Drawn for every inner corner at its place, moved or not; a corner close behind one turning the same way keeps that one's.
            var keep = variation.At(TripStream.WallOffsets, points[i]).Between(Least, Most);
            if (i > 1 && Vector3.Distance(points[i - 1], points[i]) <= Together && Side(points, i - 1) != 0 && Side(points, i - 1) == Side(points, i))
                keep = shared;
            shared = keep;
            if (pinned.Contains(i)) continue;
            var previous = moved?[i - 1] ?? points[i - 1];
            if (Offset(points[i - 1], points[i], points[i + 1], previous, keep, shortcutJoins?.Contains(i) == true) is not { } at) continue;
            moved ??= new List<Vector3>(points);
            moved[i] = at;
        }
        if (moved == null) return points;

        // Judge neighbouring corners together. Moving the first one alone can briefly turn back
        // towards the wall until the next corner moves out too. Undo the latest contributing
        // move. Offset checked its predecessor against this original point, but the next
        // moved point needs a new check from here before the rest of the run can stay.
        for (var i = 1; i < moved.Count - 1; i++)
        {
            if (!SpoilsTurn(points, moved, i)) continue;
            var first = i + 1;
            while (first > i - 1 && moved[first] == points[first]) first--;
            for (var k = first; k < moved.Count - 1; k++)
            {
                moved[k] = points[k];
                if (moved[k + 1] == points[k + 1]) break;
                // Splitting a bend round one obstacle can introduce a new left-right at the join.
                if (Zigzag(points, moved, k, rejoining: true)) continue;
                if (maps.GroundTurnClear(points[k], moved[k + 1])) break;
            }
            // The turn just before the restored point can now form a zigzag with the one before it, and a
            // corner whose turn was let stand for easing a neighbour reads two points either side: start again
            // at the first corner that can see the restored point.
            i = Math.Max(0, first - 3);
        }
        return moved;
    }

    /// <summary>Where a corner goes to keep <paramref name="keep"/> yalms off the real wall, or null when it stays.</summary>
    /// <param name="previous">The corner before it as it now is (moved or not): the piece to the new spot starts there.</param>
    private Vector3? Offset(Vector3 before, Vector3 corner, Vector3 after, Vector3 previous, float keep, bool shortcutJoin)
    {
        var back = Level(before - corner);
        var on = Level(after - corner);
        if (back.Length() < 0.05f || on.Length() < 0.05f) return null;
        // Pointing into the turn, where the wall the corner wraps stands.
        var inside = Vector3.Normalize(back) + Vector3.Normalize(on);
        if (inside.Length() < Straight || tried >= MostCorners) return null;
        tried++;
        var open = -Vector3.Normalize(inside);
        if (maps.WallDistance(corner, Most) is not { } here) return null;
        var wanted = keep - margin;
        if (here.Distance >= wanted) return null;
        // One ray each way across the corner along its bisector, from just off the corner: the left one runs out to the open side.
        var middle = here.At + open * ProbeInset;
        var across = new Vector3(open.Z, 0, -open.X) * ProbeHalf;
        if (maps.FreeWidth(middle - across, middle + across, Reach) is not { } room) return null;
        var move = MathF.Min(wanted - here.Distance, (room.Left + ProbeInset - here.Distance) / 2);
        // A shortcut needs room for its two sides as well as the centre. Halve only the
        // spare distance at its joins so the first retry needn't hug the edge again.
        var minimum = shortcutJoin ? MathF.Max(0, LeastOffEdge(maps) - here.Distance) : 0;
        for (var k = 0; k <= Halvings && here.Distance + move + margin >= Least; k++)
        {
            if (maps.WallDistance(here.At + open * move, Most) is { } there
                && there.Distance + margin >= Least && there.Distance + margin <= Most + Slack
                && maps.GroundPathClear([previous, there.At, after]))
                return there.At;
            var smaller = (move + minimum) / 2;
            if (smaller >= move) break;
            move = smaller;
        }
        return null;
    }

    /// <summary>Whether the move round corner <paramref name="i"/> spoils the turn there and one of the moves has to go.</summary>
    internal static bool SpoilsTurn(IReadOnlyList<Vector3> original, IReadOnlyList<Vector3> way, int i)
    {
        // Each rollback must restore at least one changed point, even when the map itself turns back.
        if (way[i - 1] == original[i - 1] && way[i] == original[i] && way[i + 1] == original[i + 1]) return false;
        var a = Level(way[i] - way[i - 1]);
        var b = Level(way[i + 1] - way[i]);
        var dot = Vector3.Dot(a, b);
        var size = a.Length() * b.Length();
        if (dot >= SharpCosine * size) return false;
        var oldA = Level(original[i] - original[i - 1]);
        var oldB = Level(original[i + 1] - original[i]);
        var oldDot = Vector3.Dot(oldA, oldB);
        var oldSize = oldA.Length() * oldB.Length();

        // A short left-right may already be on the map. Reject it here only when
        // this particular corner crossed from gentle to sharp.
        if (oldDot >= SharpCosine * oldSize && (Zigzag(original, way, i - 1) || Zigzag(original, way, i))) return true;

        // Never worsen a turn past a right angle on a short stretch.
        var shorterSquared = MathF.Min(oldA.LengthSquared(), oldB.LengthSquared());
        if (dot < 0) return shorterSquared <= Together * Together && dot * oldSize < oldDot * size;

        // A single step can swing sideways even at the start or within a bend. If the
        // original step was too short for an arc, keep at least half the original forward
        // component of the heading (cosine). Cross-multiply to handle zero lengths.
        // A sharper corner may stay when its own move takes the turn off a neighbour (two bends
        // sharing one turn) and no corner beside it ends up sharper than the map's sharpest there.
        const float least = WaypointTurns.LeastGroundStretch;
        return shorterSquared < least * least && 2 * dot * oldSize < oldDot * size
            && !EasesNeighbour(original, way, i);
    }

    /// <summary>
    /// Whether moving corner <paramref name="i"/> eases a neighbouring corner (compared with the same walk with only that
    /// corner put back), leaves corners <paramref name="i"/> - 1 to <paramref name="i"/> + 1 no sharper than the map's
    /// sharpest there, and makes no short left-right. False beside a step of no length.
    /// </summary>
    private static bool EasesNeighbour(IReadOnlyList<Vector3> original, IReadOnlyList<Vector3> way, int i)
    {
        if (Zigzag(original, way, i - 1) || Zigzag(original, way, i)) return false;
        var eased = false;
        var sharpestNow = 1f;
        var sharpestBefore = 1f;
        for (var k = Math.Max(1, i - 1); k <= Math.Min(way.Count - 2, i + 1); k++)
        {
            if (Cosine(way[k - 1], way[k], way[k + 1]) is not { } now
                || Cosine(original[k - 1], original[k], original[k + 1]) is not { } before) return false;
            sharpestNow = MathF.Min(sharpestNow, now);
            sharpestBefore = MathF.Min(sharpestBefore, before);
            if (k == i) continue;
            var without = k < i
                ? Cosine(way[k - 1], way[k], original[i])
                : Cosine(original[i], way[k], way[k + 1]);
            eased |= without is { } put && now > put;
        }
        return eased && sharpestNow >= sharpestBefore;
    }

    /// <summary>The cosine of the turn at <paramref name="corner"/>, or null when a step has no length.</summary>
    private static float? Cosine(Vector3 before, Vector3 corner, Vector3 after)
    {
        var a = Level(corner - before);
        var b = Level(after - corner);
        var size = a.Length() * b.Length();
        return size < 1e-6f ? null : Vector3.Dot(a, b) / size;
    }

    private static bool Zigzag(IReadOnlyList<Vector3> original, IReadOnlyList<Vector3> way, int i, bool rejoining = false)
    {
        if (i < 1 || i + 2 >= way.Count || Side(way, i) * Side(way, i + 1) >= 0) return false;
        const float least = WaypointTurns.LeastGroundStretch;
        var shortNow = Vector3.DistanceSquared(way[i], way[i + 1]) < least * least;
        var shortBefore = Vector3.DistanceSquared(original[i], original[i + 1]) < least * least;
        var originalSides = Side(original, i) * Side(original, i + 1);
        // A new connection must not introduce a reversal, even if keeping just the
        // far offset pulls a short step sideways past the minimum arc length.
        if (rejoining) return originalSides >= 0 && (shortNow || shortBefore);
        // On the first pass, reject a stretched zigzag unless both original corners
        // turned the same way round an obstacle.
        return shortNow || shortBefore && originalSides <= 0;
    }

    private static Vector3 Level(Vector3 v) => v with { Y = 0 };

    /// <summary>Which way a walk turns at corner <paramref name="i"/>: 1 one way, -1 the other, 0 hardly at all.</summary>
    private static int Side(IReadOnlyList<Vector3> points, int i)
    {
        var a = Level(points[i] - points[i - 1]);
        var b = Level(points[i + 1] - points[i]);
        var cross = a.X * b.Z - a.Z * b.X;
        var size = a.Length() * b.Length();
        return size < 1e-6f || MathF.Abs(cross) < 0.07f * size ? 0 : MathF.Sign(cross);
    }
}
