using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The eased turn a mount rides round a sharp corner the planner left plain (one it couldn't round to fit the riding speed:
/// a corner hugging a wall, legs too short for an arc). The turn rate grows smoothly from nothing, peaks and falls back to
/// nothing again (a sin^2 profile along the way, so the heading never snaps round), its peak held to <see cref="RateMost"/>:
/// a curve that cuts the corner by its <em>cut</em> (how far its middle lies inside both stretches) and starts its
/// <see cref="Lead"/> before the corner. The deeper the cut, the longer and gentler the turn: at the mount's speed the least cut
/// that keeps the peak under the cap is <see cref="LeastCut"/> (a 90-degree corner at 12 yalms a second needs 0.67, at 16 needs
/// 0.89). How deep a corner may be cut is what the map shows inside it (<see cref="Room"/>, worked out by the planner); where
/// that is less than the least cut, the mount turns standing at the corner, the last resort.
/// </summary>
/// <remarks>
/// The curve's shape depends on the turn only and scales with its length, so every number here is the unit curve's, times a
/// length. Built from these values, never copied from elsewhere: the profile is the same sin^2 easing the cruise ramps use
/// (<see cref="CruiseHeight"/>).
/// </remarks>
public static class RiddenTurn
{
    private const float Deg = MathF.PI / 180f;

    /// <summary>
    /// A corner sharper than this, riding on the ground, is turned in early: at riding speed the ordinary steering can't turn that
    /// tight without running wide of the way.
    /// </summary>
    public const float SharpCorner = 40f * Deg;

    /// <summary>A corner sharper than this (a hairpin) is always turned standing: no eased curve fits beside it.</summary>
    public const float SharpestCurved = 160f * Deg;

    /// <summary>
    /// The eased turn peaks at no more than this (a starting value: one turn a second, about what a player turning with the keys
    /// manages smoothly; the game itself would turn the character at once). Measured in the simulated character: a 90-degree
    /// corner then needs a cut of 0.67 at 12 yalms a second and 0.89 at 16.
    /// </summary>
    public const float RateMost = 360f * Deg;

    /// <summary>
    /// The steering follows the curve at up to this rate (the peak plus a quarter): a little above the curve's own peak so a frame
    /// that came late can catch up, never the snap of the old 720 degrees.
    /// </summary>
    public const float SteerRate = RateMost * 1.25f;

    /// <summary>
    /// A cut this deep needs no look at the map: the curve stays inside the map's half-yalm margin from walls and ledges round
    /// the two stretches, which the planner checked (measured at 12 yalms a second: the ride keeps within 0.47 of them). Every
    /// cut the map shows room for is on top of it.
    /// </summary>
    public const float SafeCut = 0.35f;

    /// <summary>
    /// The cuts the planner checks at a corner, shallowest first, each curve a whole line on walkable ground; the room is the
    /// deepest that passed with all before it, plus <see cref="SafeCut"/> (at most 1.55: a 120-degree corner at 16 yalms a second).
    /// </summary>
    public static readonly float[] Tries = [0.25f, 0.5f, 0.8f, 1.2f];

    /// <summary>
    /// A corner is cut deeper than the least by a share of at most this (drawn per corner): every corner isn't cut alike, and
    /// none deeper than the map's room.
    /// </summary>
    public const float CutVary = 0.4f;

    /// <summary>At most this many corners of a plan are looked at (the rest are cut no deeper than <see cref="SafeCut"/>).</summary>
    public const int MostCorners = 40;

    /// <summary>
    /// The way runs on "straight" beside a corner over points that bend it by no more than this from the stretch at the corner (an
    /// arc's first chords, a bow): a curve may start or end beyond them (it then meets the way's straight line, a hair off the bend).
    /// </summary>
    private const float GentleBend = 12f * Deg;

    /// <summary>Points on a curve (its pieces): fine enough that the steering follows it like a curve.</summary>
    private const int Pieces = 32;

    /// <summary>The unit curve (one yalm long) turning by <paramref name="turn"/>: its lead before the corner and its cut.</summary>
    private static (float Lead, float Cut) Unit(float turn)
    {
        const int steps = 96;
        var (x, y, midY) = (0.0, 0.0, 0.0);
        for (var i = 0; i < steps; i++)
        {
            var u = (i + 0.5) / steps;
            var heading = Angle(turn, u);
            x += Math.Cos(heading) / steps;
            y += Math.Sin(heading) / steps;
            if (i == steps / 2 - 1) midY = y;
        }
        // The curve ends on the way out; the corner lies where the two stretches meet (the curve is symmetric about it).
        return ((float)(y / Math.Sin(turn)), (float)midY);
    }

    /// <summary>How far the heading has turned at share <paramref name="u"/> of the curve: the integral of the sin^2 rate.</summary>
    private static double Angle(float turn, double u) => turn * (u - Math.Sin(2 * Math.PI * u) / (2 * Math.PI));

    /// <summary>The least cut whose eased turn peaks at no more than <see cref="RateMost"/> at <paramref name="speed"/> (yalms a second).</summary>
    public static float LeastCut(float turn, float speed) => 2 * turn * MathF.Max(speed, 0) * Unit(turn).Cut / RateMost;

    /// <summary>How far before the corner the curve with this cut starts (and after it, ends).</summary>
    public static float Lead(float turn, float cut)
    {
        var unit = Unit(turn);
        return cut * unit.Lead / unit.Cut;
    }

    /// <summary>The cut of the curve that starts <paramref name="lead"/> before the corner.</summary>
    public static float CutFor(float turn, float lead)
    {
        var unit = Unit(turn);
        return lead * unit.Cut / unit.Lead;
    }

    /// <summary>The turn rate the curve with this cut peaks at, at <paramref name="speed"/> (radians a second).</summary>
    public static float PeakRate(float turn, float cut, float speed) => 2 * turn * speed * Unit(turn).Cut / MathF.Max(cut, 1e-4f);

    /// <summary>The turn a way makes at <paramref name="corner"/>, across (radians; 0 for a stretch with no length).</summary>
    public static float TurnAt(Vector3 before, Vector3 corner, Vector3 after)
    {
        var a = Flat(corner - before);
        var b = Flat(after - corner);
        if (a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f) return 0;
        return MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f));
    }

    /// <summary>
    /// The eased curve round <paramref name="corner"/> with this cut, from its start on the way in to its end on the way out (both
    /// on the stretches, at their heights there; the heights between go evenly from one to the other).
    /// </summary>
    public static IReadOnlyList<Vector3> Curve(Vector3 before, Vector3 corner, Vector3 after, float cut) => Build(before, corner, after, cut).Points;

    /// <summary>The curve with this cut to ride (<see cref="RiddenCurve"/>): its points and the heading along it at each.</summary>
    public static RiddenCurve Ride(Vector3 before, Vector3 corner, Vector3 after, float cut)
    {
        var (points, headings) = Build(before, corner, after, cut);
        return new RiddenCurve(points, headings);
    }

    private static (Vector3[] Points, float[] Headings) Build(Vector3 before, Vector3 corner, Vector3 after, float cut)
    {
        var turn = TurnAt(before, corner, after);
        var into = Vector3.Normalize(Flat(corner - before));
        var outOf = Vector3.Normalize(Flat(after - corner));
        var unit = Unit(turn);
        var length = cut / unit.Cut;
        var lead = length * unit.Lead;
        var start = corner - into * lead;
        start.Y = corner.Y + (before.Y - corner.Y) * MathF.Min(1, lead / MathF.Max(Flat(corner - before).Length(), 1e-4f));
        var end = corner + outOf * lead;
        end.Y = corner.Y + (after.Y - corner.Y) * MathF.Min(1, lead / MathF.Max(Flat(after - corner).Length(), 1e-4f));
        // Sideways towards the way out.
        var side = Vector3.Normalize(outOf - into * Vector3.Dot(into, outOf));

        var points = new Vector3[Pieces + 1];
        var headings = new float[Pieces + 1];
        var headingIn = Move.Heading.Of(into);
        var turned = Move.Heading.Wrap(Move.Heading.Of(outOf) - headingIn);
        for (var k = 0; k <= Pieces; k++) headings[k] = Move.Heading.Wrap(headingIn + turned * (float)(Angle(turn, (double)k / Pieces) / MathF.Max(turn, 1e-6f)));
        points[0] = start;
        const int sub = 8;
        var (x, y) = (0.0, 0.0);
        for (var k = 1; k <= Pieces; k++)
        {
            for (var j = 0; j < sub; j++)
            {
                var u = ((k - 1) * sub + j + 0.5) / (Pieces * sub);
                var heading = Angle(turn, u);
                x += Math.Cos(heading) * length / (Pieces * sub);
                y += Math.Sin(heading) * length / (Pieces * sub);
            }
            var at = start + into * (float)x + side * (float)y;
            at.Y = start.Y + (end.Y - start.Y) * k / Pieces;
            points[k] = at;
        }
        // On the way out exactly (the sums drift by a hair).
        points[^1] = end;
        return (points, headings);
    }

    /// <summary>
    /// How far the way runs on nearly straight from corner <paramref name="c"/>, forwards (<paramref name="step"/> +1) or back (-1):
    /// along the stretch beside it and on over points that bend it by no more than <see cref="GentleBend"/>, up to a pinned point
    /// (passed exactly), a sharper bend or the leg's end; and the index it ends at.
    /// </summary>
    public static (float Length, int End) StraightOn(IReadOnlyList<Vector3> points, int c, int step, IReadOnlySet<int> pinned)
    {
        var i = c + step;
        if (i < 0 || i >= points.Count) return (0, c);
        var line = Flat(points[i] - points[c]);
        var length = line.Length();
        if (length < 1e-4f) return (0, i);
        line /= length;
        var least = MathF.Cos(GentleBend);
        while (i + step >= 0 && i + step < points.Count && i != 0 && i != points.Count - 1 && !pinned.Contains(i))
        {
            var piece = Flat(points[i + step] - points[i]);
            var size = piece.Length();
            if (size > 1e-4f && Vector3.Dot(piece / size, line) < least) break;
            length += size;
            i += step;
        }
        return (length, i);
    }

    /// <summary>
    /// The room to turn in at each sharp corner of a ridden walk (by index): the deepest cut whose curve the map shows as a whole
    /// line on walkable ground (<see cref="ITripMaps.GroundCurve"/>, every shallower one too), plus <see cref="SafeCut"/>. Pinned
    /// corners are never turned in (they are passed exactly), nor corners blunter than <see cref="SharpCorner"/> or sharper than
    /// <see cref="SharpestCurved"/>; a curve must start and end on the stretches beside its corner. Corners with no room beyond
    /// the safe cut are left out. <paramref name="budget"/> counts the corners still to be looked at for the plan.
    /// </summary>
    public static IReadOnlyDictionary<int, float>? Room(ITripMaps maps, IReadOnlyList<Vector3> points, IReadOnlySet<int> pinned, ref int budget,
        CancellationToken cancel = default)
    {
        Dictionary<int, float>? room = null;
        for (var c = 1; c < points.Count - 1 && budget > 0; c++)
        {
            if (pinned.Contains(c)) continue;
            var turn = TurnAt(points[c - 1], points[c], points[c + 1]);
            if (turn <= SharpCorner || turn > SharpestCurved) continue;
            cancel.ThrowIfCancellationRequested();
            budget--;
            var before = StraightOn(points, c, -1, pinned).Length;
            var after = StraightOn(points, c, +1, pinned).Length;
            var best = 0f;
            foreach (var cut in Tries)
            {
                var lead = Lead(turn, cut);
                if (lead > before || lead > after) break;
                // The curve, from the way's point before its start to the one after its end (both on the ground already).
                var curve = Curve(points[c - 1], points[c], points[c + 1], cut);
                var line = new List<Vector3>(curve.Count + 2) { points[Beyond(points, c, -1, lead)] };
                foreach (var p in curve)
                    if (Flat(p - line[^1]).LengthSquared() > 1e-4f) line.Add(p);
                var end = points[Beyond(points, c, +1, lead)];
                if (Flat(end - line[^1]).LengthSquared() > 1e-4f) line.Add(end);
                if (maps.GroundCurve(line, 0f) == null) break;
                best = cut;
            }
            if (best > 0) (room ??= new())[c] = best + SafeCut;
        }
        return room;
    }

    /// <summary>The first point of the way at least <paramref name="lead"/> from corner <paramref name="c"/> along it, forwards or back.</summary>
    private static int Beyond(IReadOnlyList<Vector3> points, int c, int step, float lead)
    {
        var gone = 0f;
        var i = c;
        while (i + step >= 0 && i + step < points.Count && gone < lead - 1e-3f)
        {
            gone += Flat(points[i + step] - points[i]).Length();
            i += step;
        }
        return i;
    }

    private static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);
}

/// <summary>
/// One eased curve being ridden (<see cref="RiddenTurn.Ride"/>): each frame the curve's own heading half a frame's step further
/// along than the nearest point (so the turn rate eases in and out as the profile does, whatever the frames and the speed do),
/// with a gentle pull back onto it where the character has drifted beside it (a long frame, the wander); it is left along the
/// way out.
/// </summary>
public sealed class RiddenCurve
{
    /// <summary>Further than this beside the curve, it is left (the steering goes on to the next corner as usual).</summary>
    private const float Lost = 1.5f;
    /// <summary>
    /// Drifted beside it, the heading pulls back onto it as if over this many yalms: gentle (a tenth of a yalm, under 2 degrees), and
    /// about what aiming at the corner pulled by just before the curve took over, so the heading doesn't step there.
    /// </summary>
    private const float PullOver = 4f;

    private readonly IReadOnlyList<Vector3> points;
    private readonly float[] headings;
    private readonly float[] along;
    private int segment;

    public RiddenCurve(IReadOnlyList<Vector3> points, IReadOnlyList<float> headings)
    {
        if (points.Count < 2 || headings.Count != points.Count) throw new ArgumentException("A curve needs two points and a heading at each.", nameof(points));
        this.points = points;
        this.headings = [.. headings];
        along = new float[points.Count];
        for (var i = 1; i < points.Count; i++) along[i] = along[i - 1] + Across(points[i - 1], points[i]);
    }

    /// <summary>The curve's points.</summary>
    public IReadOnlyList<Vector3> Points => points;

    /// <summary>Its end has been passed (or the character came away from it): the turn is over.</summary>
    public bool Done { get; private set; }

    /// <summary>
    /// The heading to steer along from <paramref name="at"/>: the curve's own, half of <paramref name="step"/> (the last frame's
    /// step) further along than the nearest point, pulled back towards the curve by what the character has drifted beside it.
    /// Null once it is done: its end passed, or less than a step of it left (the rate has eased out to next to nothing there).
    /// </summary>
    public float? Heading(Vector3 at, float step)
    {
        if (Done) return null;
        // The nearest point, from the piece last nearest on (the character only goes forwards along it).
        var best = float.MaxValue;
        var bestAlong = 0f;
        var bestSegment = segment;
        var nearest = points[segment];
        for (var i = Math.Max(0, segment - 1); i < Math.Min(points.Count - 1, segment + 6); i++)
        {
            var a = new Vector2(points[i].X, points[i].Z);
            var ab = new Vector2(points[i + 1].X, points[i + 1].Z) - a;
            var length = ab.Length();
            var t = length < 1e-5f ? 0 : Math.Clamp(Vector2.Dot(new Vector2(at.X, at.Z) - a, ab) / (length * length), 0f, 1f);
            var q = a + ab * t;
            var d = Vector2.Distance(new Vector2(at.X, at.Z), q);
            if (d < best - 1e-5f)
            {
                best = d;
                bestAlong = along[i] + t * length;
                bestSegment = i;
                nearest = new Vector3(q.X, at.Y, q.Y);
            }
        }
        segment = bestSegment;
        if (best > Lost || bestAlong >= along[^1] - MathF.Max(step, 0.01f))
        {
            Done = true;
            return null;
        }
        var heading = HeadingAt(bestAlong + MathF.Max(step, 0) / 2);
        if (best < 1e-4f) return heading;
        var side = MathF.Sign(Move.Heading.Wrap(Move.Heading.Of(nearest - at) - heading));
        return Move.Heading.Wrap(heading + side * MathF.Atan2(best, PullOver));
    }

    /// <summary>The curve's heading <paramref name="s"/> along it (its last past the end).</summary>
    private float HeadingAt(float s)
    {
        if (s >= along[^1]) return headings[^1];
        var i = Array.BinarySearch(along, s);
        if (i < 0) i = ~i - 1;
        i = Math.Clamp(i, 0, points.Count - 2);
        var length = along[i + 1] - along[i];
        var t = length < 1e-5f ? 0 : (s - along[i]) / length;
        return Move.Heading.Wrap(headings[i] + Move.Heading.Wrap(headings[i + 1] - headings[i]) * t);
    }

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}
