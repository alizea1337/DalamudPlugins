using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Follows one leg of a trip along its corners. A corner is left behind when it lies within reach of the way the
/// character went between two frames (so a long frame or a fast mount never misses it), or once the character has run
/// on past it. On the ground the corner must be on the character's own floor (within <see cref="FloorRise"/>); in the air
/// or under water height counts like any other direction. The leg is done when its end lies within the arrival range.
/// </summary>
public sealed class PathFollower
{
    /// <summary>On the ground, a corner this far above or below is on another floor.</summary>
    public const float FloorRise = 2.5f;
    /// <summary>Ran on past a corner and no further than this beside the way to it: it counts as passed.</summary>
    private const float PastBeside = 2.5f;

    private readonly IReadOnlyList<Vector3> points;
    private readonly bool flying;
    private readonly float arrive;
    private readonly float reach;

    /// <param name="points">The start (where the character was) and the corners to the end.</param>
    /// <param name="flying">In the air or under water: heights count.</param>
    /// <param name="arrive">The leg is done this near its end.</param>
    /// <param name="reach">A corner is passed this near the way the character went.</param>
    public PathFollower(IReadOnlyList<Vector3> points, bool flying, float arrive, float reach = 0.6f)
    {
        if (points.Count == 0) throw new ArgumentException("A path needs at least one point.", nameof(points));
        this.points = points;
        this.flying = flying;
        this.arrive = arrive;
        this.reach = reach;
        Next = Math.Min(1, points.Count - 1);
        Arrived = points.Count == 1;
    }

    /// <summary>The corner being headed for.</summary>
    public int Next { get; private set; }

    public bool Arrived { get; private set; }

    public bool Flying => flying;

    public Vector3 Target => points[Next];

    public Vector3 End => points[^1];

    public IReadOnlyList<Vector3> Points => points;

    /// <summary>The turn to make at the corner headed for, in radians (0 at the end or going straight on).</summary>
    public float TurnAtTarget
    {
        get
        {
            if (Next == 0 || Next >= points.Count - 1) return 0;
            var a = Flat(points[Next] - points[Next - 1]);
            var b = Flat(points[Next + 1] - points[Next]);
            if (a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f) return 0;
            var cos = Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f);
            return MathF.Acos(cos);
        }
    }

    /// <summary>The character went from <paramref name="previous"/> to <paramref name="now"/> this frame: corners passed are left behind.</summary>
    public void Advance(Vector3 previous, Vector3 now)
    {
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
        if (Near(points[^1], now, arrive)) Arrived = true;
    }

    /// <summary>The way still to go from <paramref name="now"/>, along the corners left.</summary>
    public float Remaining(Vector3 now)
    {
        if (Arrived) return 0;
        var sum = Length(Target - now);
        for (var i = Next + 1; i < points.Count; i++) sum += (points[i] - points[i - 1]).Length();
        return sum;
    }

    /// <summary>How far the character is from the stretch it should be on.</summary>
    public float OffPath(Vector3 now)
    {
        if (Next == 0) return Length(points[0] - now);
        return Length(ToSegment(now, points[Next - 1], points[Next]) - now);
    }

    private bool Passed(Vector3 corner, Vector3 previous, Vector3 now)
    {
        if (!flying && MathF.Abs(corner.Y - now.Y) > FloorRise) return false;
        if (Length(ToSegment(corner, previous, now) - corner) <= reach) return true;
        if (Next == 0) return false;
        // Run on past it: beyond the corner along the way to it, and not far beside that way.
        var from = points[Next - 1];
        var leg = Flat(corner - from);
        var length = leg.Length();
        if (length < 1e-4f) return true;
        var along = Vector3.Dot(Flat(now - from), leg) / length;
        if (along < length) return false;
        var beside = Length(Flat(now - from) - leg / length * along);
        return beside <= PastBeside;
    }

    private bool Near(Vector3 a, Vector3 b, float range)
        => flying ? Vector3.Distance(a, b) <= range
            : Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z)) <= range && MathF.Abs(a.Y - b.Y) <= MathF.Max(FloorRise, range);

    /// <summary>The point of segment a-b nearest p (on the ground, nearest across).</summary>
    private Vector3 ToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = Flat(b - a);
        var len = ab.LengthSquared();
        if (len < 1e-8f) return a;
        var t = Math.Clamp(Vector3.Dot(Flat(p - a), ab) / len, 0f, 1f);
        return a + (b - a) * t;
    }

    private Vector3 Flat(Vector3 v) => flying ? v : new Vector3(v.X, 0, v.Z);

    private float Length(Vector3 v) => Flat(v).Length();
}
