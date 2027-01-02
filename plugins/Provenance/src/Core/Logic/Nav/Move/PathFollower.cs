using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Follows one leg of a trip along its corners. A corner is left behind when it lies within reach of the way the
/// character went between two frames (so a long frame or a fast mount never misses it), or once the character has run
/// on past it. On the ground the corner must be on the character's own floor (within <see cref="FloorRise"/>); in the air
/// or under water height counts like any other direction. The leg is done when its end lies within the arrival range.
/// </summary>
public sealed class PathFollower
{
    internal const float DefaultReach = 0.6f;
    private const float MinSegmentSquared = 1e-8f;

    /// <summary>On the ground, a corner this far above or below is on another floor.</summary>
    public const float FloorRise = 2.5f;
    /// <summary>Ran on past a corner and no further than this beside the way to it: it counts as passed.</summary>
    private const float PastBeside = 2.5f;
    /// <summary>
    /// In the air an inner corner the way turns at by no more than <see cref="GentleTurn"/> (a corner arc's chords, a nearly
    /// straight bend) is passed within this: aiming at the next one from this far before it leaves the way by under a third
    /// of a yalm (inside the half yalm the flight map keeps at its least), while closing in on it from slightly beside it would swing the wanted
    /// heading round for nothing.
    /// </summary>
    private const float GentleReach = 1.5f;
    private const float GentleTurn = 12f * MathF.PI / 180f;

    private readonly IReadOnlyList<Vector3> points;
    private readonly bool flying;
    private readonly float arrive;
    private readonly float reach;
    private readonly bool preciseEnd;

    /// <param name="points">The start (where the character was) and the corners to the end.</param>
    /// <param name="flying">In the air or under water: heights count.</param>
    /// <param name="arrive">The leg is done this near its end.</param>
    /// <param name="reach">A corner is passed this near the way the character went.</param>
    public PathFollower(IReadOnlyList<Vector3> points, bool flying, float arrive, float reach = DefaultReach, bool preciseEnd = false)
    {
        if (points.Count == 0) throw new ArgumentException("A path needs at least one point.", nameof(points));
        this.points = points;
        this.flying = flying;
        this.arrive = arrive;
        this.reach = reach;
        this.preciseEnd = preciseEnd;
        Next = Math.Min(1, points.Count - 1);
        Arrived = points.Count == 1 && !preciseEnd;
    }

    /// <summary>A follower as this one is now, to go on from here a second time.</summary>
    internal PathFollower Copy() => (PathFollower)MemberwiseClone();

    /// <summary>How close a ground stride can leave the character and still pass a corner.</summary>
    internal float Reach => reach;

    /// <summary>
    /// The map's ground, asked before a corner is left behind from beside it: only where it goes on to the next corner, else no sooner than
    /// <see cref="Trip.CreepCorridor"/> from the corner (null: within reach is enough).
    /// </summary>
    internal GroundTo? CornerGround { get; set; }

    internal IReadOnlySet<int> ShortcutBends { get; init; } = TripLeg.NoPins;

    /// <summary>In the air: the corners left only nearer to them than elsewhere, and how near (<see cref="TripLeg.Close"/>).</summary>
    internal IReadOnlyDictionary<int, float> Close { get; init; } = TripLeg.NoneClose;

    /// <summary>How far before an inner corner of a flight the mount turns for the next one, by the turn there in radians.</summary>
    internal static float EarlyAt(float turn) => turn <= GentleTurn ? GentleReach : DefaultReach;
    internal bool AtShortcutBend => WalkShortcuts.AtBend(ShortcutBends, Next);
    internal bool BetweenShortcutBends => ShortcutBends.Contains(Next);
    internal bool TightShortcutBend => BetweenShortcutBends || AtShortcutBend && TurnAt(Next) > RiddenTurn.SharpCorner;
    internal bool LeavingShortcutBend => ShortcutBends.Contains(Next - 1);

    internal bool OnShortcut(Vector3 at, IReadOnlyList<(Vector3 From, Vector3 To)>? lines)
    {
        if (lines == null || flying) return false;
        // The walker can pass a corner one reach off the line and then be
        // pushed sideways by an obstacle. Check each pass through that area
        // separately, as a ramp can cross it again on a different floor.
        var range = 2 * reach;
        var height = GroundSettings.Game.AgentHeight;
        for (var i = 0; i < lines.Count;)
        {
            // Only the nearest point of this pass counts. A sample further
            // down a slope can be near the walker's height on another floor.
            var (from, to) = lines[i++];
            var nearest = ToSegment(at, from, to);
            while (i < lines.Count && lines[i].From == to && Length(to - at) <= range)
            {
                // A switchback can turn within the circle. A right angle or
                // reversal starts another pass even for a post beyond the bend.
                // On gentler turns, look for the path coming towards us again.
                var towards = Flat(at - to);
                var incoming = Flat(to - from);
                var outgoing = Flat(lines[i].To - to);
                if (Vector3.Dot(incoming, outgoing) <= 0
                    || Vector3.Dot(towards, incoming) <= 0 && Vector3.Dot(towards, outgoing) > 0) break;
                var here = ToSegment(at, to, lines[i].To);
                if (Flat(here - nearest).LengthSquared() < MinSegmentSquared && MathF.Abs(here.Y - nearest.Y) >= height) break;
                if (Flat(here - at).LengthSquared() < Flat(nearest - at).LengthSquared()) nearest = here;
                (from, to) = lines[i++];
            }

            if (Length(nearest - at) <= range && MathF.Abs(at.Y - nearest.Y) < height) return true;
        }
        return false;
    }

    /// <summary>The arrival radius at the end of this leg.</summary>
    internal float Arrive => arrive;

    /// <summary>The corner being headed for.</summary>
    public int Next { get; private set; }

    public bool Arrived { get; private set; }

    /// <summary>A frame carried the character across a precise standing position and out the other side.</summary>
    public bool OvershotStandingPosition { get; private set; }

    public bool Flying => flying;

    public Vector3 Target => points[Next];

    /// <summary>
    /// A straight climb or dive from here passes within reach of the current corner. A lift (<paramref name="lift"/>: in the air,
    /// only up or down put in) under way for a corner holds while the mount stays within <see cref="VerticalHold"/> across of it: a
    /// mount drifting a tenth of a yalm past reach mid-climb would otherwise be steered at a corner nearly straight above it, whose
    /// heading swings all the way round. The hold lasts only while the follower is asked every frame (<see cref="Advance"/> counts
    /// them): a frame steered some other way (a ramp's climb) ends it, so a climb begun afterwards starts within reach again. A held
    /// lift that crosses its corner's height passes the corner (<see cref="Passed"/>). A climb or dive with push along the facing
    /// (under water) never holds: the push itself carries it off the corner, so it is steered back from past reach as before.
    /// </summary>
    public bool CanPassVertically(Vector3 at, bool lift = false)
    {
        if (!flying) return false;
        var held = lift && verticalFor == Next && verticalAsked == advanced - 1;
        verticalAsked = lift ? advanced : -2;
        var within = held ? MathF.Max(reach, VerticalHold) : Next == points.Count - 1 ? MathF.Min(reach, arrive) : reach;
        // Flown close up to: neither the last of a slope to it nor the last way across to it is a lift.
        if (!held && Close.TryGetValue(Next, out var near) && Next > 0
            && (MathF.Abs(at.Y - Target.Y) <= reach || Vector2.DistanceSquared(new(points[Next - 1].X, points[Next - 1].Z), new(Target.X, Target.Z)) > reach * reach))
            within = MathF.Min(within, near);
        if (Vector2.DistanceSquared(new(at.X, at.Z), new(Target.X, Target.Z)) <= within * within)
        {
            verticalFor = Next;
            return true;
        }
        verticalFor = -1;
        return false;
    }

    /// <summary>A straight climb or dive under way keeps on while the mount is this near its corner, across.</summary>
    private const float VerticalHold = 1.5f;
    /// <summary>The corner a straight climb or dive is under way for (-1: none).</summary>
    private int verticalFor = -1;
    /// <summary>Frames followed (<see cref="Advance"/>), and the one in which <see cref="CanPassVertically"/> was last asked.</summary>
    private int advanced, verticalAsked = -2;

    public Vector3 End => points[^1];

    public IReadOnlyList<Vector3> Points => points;

    /// <summary>The turn to make at a corner, in radians (0 at the start, the end, or going straight on).</summary>
    public float TurnAt(int corner)
    {
        if (corner <= 0 || corner >= points.Count - 1) return 0;
        var a = Flat(points[corner] - points[corner - 1]);
        var b = Flat(points[corner + 1] - points[corner]);
        if (a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f) return 0;
        var cos = Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f);
        return MathF.Acos(cos);
    }

    /// <summary>The character went from <paramref name="previous"/> to <paramref name="now"/> this frame: corners passed are left behind.</summary>
    public void Advance(Vector3 previous, Vector3 now)
    {
        advanced++;
        if (Arrived) return;
        while (Next < points.Count)
        {
            var corner = points[Next];
            if (!Passed(corner, previous, now)) break;
            if (Next == points.Count - 1)
            {
                Arrived = true;
                return;
            }
            Next++;
        }
        if (preciseEnd ? AtStandingPosition(now, End, arrive) : Near(End, now, arrive, flying)) Arrived = true;
        if (!flying) return;
        var off = Vector3.Distance(now, points[Next]);
        if (nearestTo != Next) (nearestTo, nearest, SwungPast) = (Next, off, false);
        nearest = MathF.Min(nearest, off);
        SwungPast |= off > nearest + AwayAgain;
    }

    /// <summary>
    /// Leaves the corner being headed for behind before reaching it: the trip turns in early for it (a ridden sharp corner) and
    /// heads for the next one. Not the last corner.
    /// </summary>
    public void PassCorner()
    {
        if (!Arrived && Next < points.Count - 1) Next++;
    }

    /// <summary>The way still to go from <paramref name="now"/>, along the corners left.</summary>
    public float Remaining(Vector3 now)
    {
        if (Arrived) return 0;
        var sum = Length(Target - now);
        for (var i = Next + 1; i < points.Count; i++) sum += (points[i] - points[i - 1]).Length();
        return sum;
    }

    /// <summary>
    /// In the air: the character has come away from the corner being headed for again by more than <see cref="AwayAgain"/> without
    /// passing it. It stays so until the corner is reached. Aimed at while turning at full speed it could be circled for good, so the
    /// trip turns the mount to it first.
    /// </summary>
    public bool SwungPast { get; private set; }
    private const float AwayAgain = 1f;
    /// <summary>The nearest the character has been to a corner in the air, and which.</summary>
    private float nearest;
    private int nearestTo = -1;

    private bool Passed(Vector3 corner, Vector3 previous, Vector3 now)
    {
        if (preciseEnd && Next == points.Count - 1)
        {
            if (AtStandingPosition(now, corner, arrive)) return true;
            OvershotStandingPosition = MathF.Abs(now.Y - corner.Y) <= StandingFloor && Length(ToSegment(corner, previous, now) - corner) <= arrive;
            return false;
        }
        if (!flying && MathF.Abs(corner.Y - now.Y) > FloorRise) return false;
        // The leg ends only inside its own arrival range, even if a long frame went right through it.
        // Passing beside the next corner is enough to turn, but not enough to start a link or land.
        if (Next == points.Count - 1)
        {
            // If a lift drifted past the end, steer back horizontally instead of bobbing beside it.
            if (verticalFor == Next && (previous.Y - corner.Y) * (now.Y - corner.Y) <= 0) verticalFor = -1;
            return Length(ToSegment(corner, previous, now) - corner) <= arrive;
        }
        // A lift held past reach (on a steep leg that isn't quite straight, a mount kept off it by a cliff face) passes its corner
        // once it crosses the corner's height: else it climbed past, turned to dive, and went up and down beside it.
        if (verticalFor == Next && verticalAsked == advanced - 1
            && (previous.Y - corner.Y) * (now.Y - corner.Y) <= 0 && previous.Y != now.Y
            && Vector2.DistanceSquared(new(now.X, now.Z), new(corner.X, corner.Z)) <= VerticalHold * VerticalHold)
            return true;
        var within = flying && TurnAt(Next) <= GentleTurn ? MathF.Max(reach, GentleReach) : reach;
        var marked = Close.TryGetValue(Next, out var near);
        // Never sooner than without the mark: it was worked out for the way in the plan had, a new start can turn harder here.
        if (marked) within = MathF.Min(within, near);
        // Stay close to a sharp first corner and each short step before aiming down the exit.
        if (TightShortcutBend)
            within = MathF.Min(within, Trip.CreepCorridor);
        var off = Length(ToSegment(corner, previous, now) - corner);
        if (off <= within && (off <= Trip.CreepCorridor || CornerGround == null || CornerGround(now, points[Next + 1]))) return true;
        if (Next == 0) return false;
        // Run on past it: beyond the corner along the way to it, and not far beside that way.
        var from = points[Next - 1];
        var leg = Flat(corner - from);
        var length = leg.Length();
        if (length < 1e-4f) return true;
        var along = Vector3.Dot(Flat(now - from), leg) / length;
        if (along < length) return false;
        // Up from the ground the mount can hang higher than a first free point to its side: past it only once it has come across to it.
        if (marked && Next == 1)
        {
            Vector2 side = new(leg.X, leg.Z), come = new(now.X - from.X, now.Z - from.Z);
            if (side.Length() > near && Vector2.Dot(come, side) < side.LengthSquared()) return false;
        }
        var beside = Length(Flat(now - from) - leg / length * along);
        return beside <= PastBeside;
    }

    internal static bool CanJoinWalk(TripLeg leg, Vector3 here)
    {
        var path = new PathFollower(leg.Points, false, Trip.EndArrive) { ShortcutBends = leg.ShortcutBends };
        path.Advance(here, here);
        return GroundStepNear(here, path.points[path.Next - 1], path.Target, path.reach);
    }

    internal static bool GroundStepNear(Vector3 at, Vector3 from, Vector3 to, float range)
        => NearGround(at, ToSegment(at, from, to, flying: false), range);

    internal static bool Near(Vector3 a, Vector3 b, float range, bool flying)
        => flying ? Vector3.Distance(a, b) <= range : NearGround(a, b, range);

    private static bool NearGround(Vector3 a, Vector3 b, float range)
        => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z)) <= range && MathF.Abs(a.Y - b.Y) <= MathF.Max(FloorRise, range);

    private const float StandingFloor = 0.5f;

    internal static bool AtStandingPosition(Vector3 feet, Vector3 stand, float range)
        => MathF.Abs(feet.Y - stand.Y) <= StandingFloor
           && Vector2.DistanceSquared(new(feet.X, feet.Z), new(stand.X, stand.Z)) <= range * range;

    /// <summary>The point of segment a-b nearest p (on the ground, nearest across).</summary>
    private Vector3 ToSegment(Vector3 p, Vector3 a, Vector3 b) => ToSegment(p, a, b, flying);

    private static Vector3 ToSegment(Vector3 p, Vector3 a, Vector3 b, bool flying)
    {
        var ab = b - a;
        var ap = p - a;
        if (!flying) ab.Y = ap.Y = 0;
        var len = ab.LengthSquared();
        if (len < MinSegmentSquared) return a;
        var t = Math.Clamp(Vector3.Dot(ap, ab) / len, 0f, 1f);
        return a + (b - a) * t;
    }

    private Vector3 Flat(Vector3 v) => flying ? v : new Vector3(v.X, 0, v.Z);

    private float Length(Vector3 v) => Flat(v).Length();
}
