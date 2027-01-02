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
/// 0.89). How deep a corner may be cut is what the map shows inside it (<see cref="Room"/>, worked out by the planner). A corner
/// hugging a wall has no room inside: there the curve swings out instead (<see cref="Swing"/>: out to the open side before the
/// corner, its innermost point at the corner, back after it) where the map has room outside; where it has none, the corner is
/// turned on the curve that fits at a faster rate, up to <see cref="FastestRate"/> for that corner only; standing at the corner
/// is the last resort.
/// </summary>
/// <remarks>
/// The curve's shape depends on the turn only and scales with its length, so every number here is the unit curve's, times a
/// length. Built from these values, never copied from elsewhere: the profile is a sin^2 easing.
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
    /// A corner with no room for the eased turn at <see cref="RateMost"/>, inside or swinging out, is turned on the curve that fits
    /// at up to this rate (that corner only; a starting value, the old snap turn's rate), before standing to turn: a 90-degree
    /// corner hugging a wall is ridden on the safe cut at up to 12 yalms a second.
    /// </summary>
    public const float FastestRate = 720f * Deg;

    /// <summary>A curve turning at <paramref name="peak"/> is steered along at up to this (a quarter more, for a frame that came late).</summary>
    public static float SteerRateFor(float peak) => MathF.Max(SteerRate, peak * 1.25f);

    /// <summary>
    /// A cut this deep at a single corner needs no look at the map: the curve stays inside the map's 0.4-yalm margin from walls and
    /// ledges round the two stretches, which the planner checked.
    /// Every cut the map shows room for is on top of it. Not at a joined corner (<see cref="CornerAt"/>): its curve runs round the
    /// apex where the stretches meet, outside the bevel's own corners, and can sit 0.76 outside the checked chords (<see cref="Safe"/>).
    /// </summary>
    public const float SafeCut = 0.35f;

    /// <summary>The cut a corner may take without a look at the map: <see cref="SafeCut"/> at a single corner, none at a joined one.</summary>
    public static float Safe(TurnCorner corner) => corner.First == corner.Last ? SafeCut : 0f;

    /// <summary>A joined corner's curve shallower than this isn't looked for (it would barely turn in at all).</summary>
    private const float LeastJoinedCut = 0.05f;

    /// <summary>
    /// A swung curve is checked this far clear on its outside too (the ride strays up to about half a yalm outside its line, and the
    /// swing runs out into the open side, where nothing else was checked).
    /// </summary>
    public const float SwingClearance = 0.35f;

    /// <summary>
    /// The cuts the planner checks at a corner, shallowest first, each curve a whole line on walkable ground; the room is the
    /// deepest that passed with all before it, plus the corner's safe cut (<see cref="Safe"/>) (at most 1.55: a 120-degree corner at 16 yalms a second).
    /// </summary>
    public static readonly float[] Tries = [0.25f, 0.5f, 0.8f, 1.2f];

    /// <summary>
    /// A corner is cut deeper than the least by a share of at most this (drawn per corner): every corner isn't cut alike, and
    /// none deeper than the map's room.
    /// </summary>
    public const float CutVary = 0.4f;

    /// <summary>
    /// How far a curve may swing out to the open side, tried smallest first (<see cref="Swing"/>): the swing room is the largest that
    /// passed with all before it. A 90-degree corner hugging a wall swings out by its least cut (0.67 at 12 yalms a second, 0.89 at 16).
    /// </summary>
    public static readonly float[] SwingTries = [0.25f, 0.5f, 0.8f, 1.2f, 1.6f];

    /// <summary>A corner sharper than this never swings out: the swung curve would start past the corner itself.</summary>
    public const float SwingMost = 120f * Deg;

    /// <summary>
    /// The planner looks for swing room where the room inside is short of the least cut at the plan's riding speed times this (a
    /// ride a third faster than planned, 16 yalms a second for 12, still finds it).
    /// </summary>
    public const float SwingSpeedMargin = 4f / 3f;

    /// <summary>At most this many corners of a plan are looked at (the rest are cut no deeper than <see cref="SafeCut"/>).</summary>
    public const int MostCorners = 40;

    /// <summary>
    /// The way runs on "straight" beside a corner over points that bend it by no more than this from the stretch at the corner (an
    /// arc's first chords): a curve may start or end beyond them (it then meets the way's straight line, a hair off the bend).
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
    public static RiddenCurve Ride(Vector3 before, Vector3 corner, Vector3 after, float cut, float rate = SteerRate)
    {
        var (points, headings) = Build(before, corner, after, cut);
        return new RiddenCurve(points, headings, rate);
    }

    /// <summary>
    /// The curve that swings out round <paramref name="corner"/>: the eased curve with this cut, moved out along the corner's bisector
    /// until its innermost point lies <paramref name="cut"/> − <paramref name="swing"/> inside the corner (at the corner itself when they
    /// are equal, as for a corner hugging a wall), joined to the way in and to the way out by an eased sideways shift of
    /// <paramref name="swing"/> over <see cref="SwingEase"/> (its heading and its turn rate start and end at the way's own). It runs from its
    /// start on the way in to its end on the way out; its turn peaks as the unmoved curve's does.
    /// </summary>
    public static RiddenCurve Swing(Vector3 before, Vector3 corner, Vector3 after, float cut, float swing, float rate = SteerRate)
    {
        var (points, headings) = BuildSwing(before, corner, after, cut, swing);
        return new RiddenCurve(points, headings, rate);
    }

    /// <summary>The swung curve's points (<see cref="Swing"/>).</summary>
    public static IReadOnlyList<Vector3> SwingCurve(Vector3 before, Vector3 corner, Vector3 after, float cut, float swing)
        => BuildSwing(before, corner, after, cut, swing).Points;

    /// <summary>
    /// The swung curve (<see cref="Swing"/>) moved <paramref name="by"/> further out, each point square to the curve's heading there, away
    /// from the inside of the turn: what the curve's outside must keep clear of.
    /// </summary>
    public static IReadOnlyList<Vector3> SwingOutside(Vector3 before, Vector3 corner, Vector3 after, float cut, float swing, float by)
    {
        var (points, headings) = BuildSwing(before, corner, after, cut, swing);
        // Which way the turn goes across (as the corner's side): the outside lies square to the heading on the other hand.
        var a = Flat(corner - before);
        var b = Flat(after - corner);
        var turn = MathF.Sign(a.X * b.Z - a.Z * b.X);
        var outside = new Vector3[points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            var u = Move.Heading.Direction(headings[i]);
            outside[i] = points[i] + new Vector3(u.Z, 0, -u.X) * (turn * by);
        }
        return outside;
    }

    /// <summary>How far before the corner the swung curve starts (<see cref="Swing"/>), and after it ends, along the way.</summary>
    public static float SwingLead(float turn, float cut, float swing)
        // The unmoved curve's lead, less how far the move carries its start along the way, plus the shift's own length.
        => Lead(turn, cut) - swing * MathF.Tan(turn / 2) + SwingEase(swing);

    /// <summary>The length of way over which the swung curve shifts out (and back): gentle, under 15 degrees off the way.</summary>
    public static float SwingEase(float swing) => Math.Clamp(swing * 8f, 3f, 8f);

    private const int SwingPieces = 12;

    private static (Vector3[] Points, float[] Headings) BuildSwing(Vector3 before, Vector3 corner, Vector3 after, float cut, float swing)
    {
        var turn = TurnAt(before, corner, after);
        var into = Vector3.Normalize(Flat(corner - before));
        var outOf = Vector3.Normalize(Flat(after - corner));
        var (curve, curveHeadings) = Build(before, corner, after, cut);
        // Out along the bisector, away from the inside of the turn, by as much as puts the curve's ends `swing` beside the way.
        var shift = -Vector3.Normalize(outOf - into) * (swing / MathF.Cos(turn / 2));
        // Across the way in and the way out, towards the inside of the turn.
        var sideIn = Vector3.Normalize(outOf - into * Vector3.Dot(into, outOf));
        var sideOut = Vector3.Normalize(-into + outOf * Vector3.Dot(into, outOf));
        var ease = SwingEase(swing);
        var start = curve[0] + shift;
        var end = curve[^1] + shift;
        var a = OnStretch(before, corner, start + sideIn * swing - into * ease);
        var b = OnStretch(corner, after, end + sideOut * swing + outOf * ease);

        var points = new List<Vector3>(curve.Length + 2 * SwingPieces);
        var headings = new List<float>(curve.Length + 2 * SwingPieces);
        // The shift out: sideways by swing * F(u) along the ease, F the integral of the sin^2 profile (no kink at either end).
        for (var k = 0; k < SwingPieces; k++)
        {
            var u = (float)k / SwingPieces;
            var p = a + into * (ease * u) - sideIn * (swing * Eased(u));
            p.Y = a.Y + (start.Y - a.Y) * u;
            points.Add(p);
            headings.Add(Move.Heading.Of(into - sideIn * (swing / ease * Slope(u))));
        }
        for (var k = 0; k < curve.Length; k++)
        {
            points.Add(curve[k] + shift);
            headings.Add(curveHeadings[k]);
        }
        // And back in onto the way out.
        for (var k = 1; k <= SwingPieces; k++)
        {
            var u = (float)k / SwingPieces;
            var p = end + outOf * (ease * u) + sideOut * (swing * Eased(u));
            p.Y = end.Y + (b.Y - end.Y) * u;
            points.Add(p);
            headings.Add(Move.Heading.Of(outOf + sideOut * (swing / ease * Slope(u))));
        }
        points[^1] = b;
        return ([.. points], [.. headings]);

        static float Eased(float u) => u - MathF.Sin(2 * MathF.PI * u) / (2 * MathF.PI);
        static float Slope(float u) => 1 - MathF.Cos(2 * MathF.PI * u);
    }

    /// <summary>A point beside a stretch, at the stretch's height where it lies along it.</summary>
    private static Vector3 OnStretch(Vector3 from, Vector3 to, Vector3 p)
    {
        var line = Flat(to - from);
        var t = line.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector3.Dot(Flat(p - from), line) / line.LengthSquared(), 0f, 1f);
        p.Y = from.Y + (to.Y - from.Y) * t;
        return p;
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
    /// Corners of the way this close together, turning the same way by more than <see cref="MergeBend"/> each, are one corner to turn
    /// at (<see cref="CornerAt"/>): the map bevels a wall's corner into two or three corners half a yalm apart (the corners moved off the
    /// wall can end up a yalm and a half apart), each turning less than a sharp corner, which together turn as one.
    /// </summary>
    public const float OneCornerWithin = 2.5f;

    /// <summary>
    /// Only corners turning more than this are joined into one (<see cref="OneCornerWithin"/>): a bevel's corners turn 30 to 45 degrees
    /// each, a corner arc's chords 15 at most (<see cref="WaypointTurns"/>), and an arc is followed as it is.
    /// </summary>
    private const float MergeBend = 20f * Deg;

    /// <summary>
    /// The corner of the way that starts at index <paramref name="c"/>: that corner alone, or with the corners right after it that turn
    /// the same way within <see cref="OneCornerWithin"/> of each other (none pinned), as one (<see cref="TurnCorner"/>), its apex where
    /// the stretch before the first and the stretch after the last meet. Null at the way's ends, at a pinned corner or one that doesn't
    /// turn.
    /// </summary>
    public static TurnCorner? CornerAt(IReadOnlyList<Vector3> points, int c, IReadOnlySet<int> pinned)
    {
        if (c <= 0 || c >= points.Count - 1 || pinned.Contains(c)) return null;
        var first = Side(points, c);
        if (first == 0) return null;
        var last = c;
        while (last + 1 < points.Count - 1 && !pinned.Contains(last + 1) && Flat(points[last + 1] - points[last]).Length() <= OneCornerWithin
               && Side(points, last + 1) == first && TurnAt(points[last], points[last + 1], points[last + 2]) > MergeBend)
            last++;
        if (last == c || TurnAt(points[c - 1], points[c], points[c + 1]) <= MergeBend)
            return new TurnCorner(c, c, points[c - 1], points[c], points[c + 1], TurnAt(points[c - 1], points[c], points[c + 1]));
        // Where the stretch into the first corner and the one out of the last meet.
        var (p, u) = (points[c - 1], Flat(points[c] - points[c - 1]));
        var (q, v) = (points[last + 1], Flat(points[last + 1] - points[last]));
        var across = u.X * v.Z - u.Z * v.X;
        if (MathF.Abs(across) < 1e-6f) return new TurnCorner(c, c, points[c - 1], points[c], points[c + 1], TurnAt(points[c - 1], points[c], points[c + 1]));
        var w = q - p;
        var t = (w.X * v.Z - w.Z * v.X) / across;
        var apex = p + u * t;
        var middle = (points[c] + points[last]) / 2;
        // A meeting point far off (stretches nearly parallel) or behind the way makes no corner: the first corner alone.
        if (t <= 0 || Flat(apex - middle).Length() > 2 * OneCornerWithin)
            return new TurnCorner(c, c, points[c - 1], points[c], points[c + 1], TurnAt(points[c - 1], points[c], points[c + 1]));
        apex.Y = middle.Y;
        return new TurnCorner(c, last, points[c - 1], apex, points[last + 1], TurnAt(points[c - 1], apex, points[last + 1]));
    }

    /// <summary>Which way the way turns at corner <paramref name="c"/> across (+1, -1; 0 straight on or a stretch with no length).</summary>
    private static int Side(IReadOnlyList<Vector3> points, int c)
    {
        var a = Flat(points[c] - points[c - 1]);
        var b = Flat(points[c + 1] - points[c]);
        var cross = a.X * b.Z - a.Z * b.X;
        return a.LengthSquared() < 1e-6f || b.LengthSquared() < 1e-6f || MathF.Abs(cross) < 1e-6f ? 0 : MathF.Sign(cross);
    }

    /// <summary>How far the way runs on straight before a corner's apex, back to the bend before it.</summary>
    public static float WayBefore(IReadOnlyList<Vector3> points, TurnCorner corner, IReadOnlySet<int> pinned)
        => Flat(corner.Apex - points[corner.First]).Length() + StraightOn(points, corner.First, -1, pinned).Length;

    /// <summary>How far the way runs on straight after a corner's apex, up to the next bend (and its index).</summary>
    public static (float Length, int End) WayAfter(IReadOnlyList<Vector3> points, TurnCorner corner, IReadOnlySet<int> pinned)
    {
        var (length, end) = StraightOn(points, corner.Last, +1, pinned);
        return (Flat(points[corner.Last] - corner.Apex).Length() + length, end);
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

    // Both pricing and steering count the ordinary sharp turns before a shortcut. Beyond
    // the probe budget a joined turn still needs marking, but gets no room to turn in.
    internal static (TurnCorner Bend, bool CanProbe)? NextSharp(IReadOnlyList<Vector3> points, IReadOnlySet<int> pinned,
        ref int next, ref int budget)
    {
        while (next < points.Count - 1)
        {
            if (CornerAt(points, next++, pinned) is not { } k) continue;
            next = k.Last + 1;
            if (k.Turn <= SharpCorner) continue;
            var probe = budget > 0 && k.Turn <= SharpestCurved;
            if (probe) budget--;
            return (k, probe);
        }
        return null;
    }

    /// <summary>
    /// The room to turn in at each sharp corner of a ridden walk (by index): the deepest cut whose curve the map shows as a whole
    /// line on walkable ground (<see cref="ITripMaps.GroundCurve"/>, every shallower one too), plus <see cref="SafeCut"/>. Pinned
    /// corners are never turned in (they are passed exactly), nor corners blunter than <see cref="SharpCorner"/> or sharper than
    /// <see cref="SharpestCurved"/>; a curve must start and end on the stretches beside its corner. Single corners with no room beyond
    /// the safe cut are left out of <c>Inside</c>; a joined corner (<see cref="CornerAt"/>) with none, whose safe cut is no cut at all
    /// (<see cref="Safe"/>), gets the curve its way before and after fits, up to the safe cut, when the map shows that whole (the room is
    /// then that cut, nothing on top). Where the room inside is short of what the turn needs at a third over
    /// <paramref name="speed"/> (the plan's riding speed), the room to swing out is measured too (<c>Out</c>, <see cref="Swing"/>): the
    /// largest of <see cref="SwingTries"/> whose swung curve, its innermost point at the deepest cut found inside (at the corner for
    /// a corner hugging a wall), the map shows whole and <see cref="SwingClearance"/> clear on its outside, every smaller one too. <paramref name="budget"/> counts the corners still to
    /// be looked at for the plan.
    /// </summary>
    public static (IReadOnlyDictionary<int, float>? Inside, IReadOnlyDictionary<int, float>? Out) Room(ITripMaps maps, IReadOnlyList<Vector3> points,
        IReadOnlySet<int> pinned, float speed, ref int budget, CancellationToken cancel = default)
    {
        Dictionary<int, float>? room = null, swing = null;
        var next = 1;
        while (budget > 0 && NextSharp(points, pinned, ref next, ref budget) is { } sharp)
        {
            if (!sharp.CanProbe) continue;
            var k = sharp.Bend;
            cancel.ThrowIfCancellationRequested();
            var before = WayBefore(points, k, pinned);
            var after = WayAfter(points, k, pinned).Length;
            var (best, shown) = InsideRoom(maps, points, k, MathF.Min(before, after));
            if (shown > 0 && (best > 0 || k.First != k.Last)) (room ??= new())[k.First] = shown;
            if (k.Turn > SwingMost || shown >= LeastCut(k.Turn, speed * SwingSpeedMargin)) continue;
            var most = 0f;
            foreach (var wide in SwingTries)
            {
                var lead = SwingLead(k.Turn, best + wide, wide);
                if (lead > before || lead > after) break;
                if (!Whole(maps, points, k, lead, SwingCurve(k.Before, k.Apex, k.After, best + wide, wide))
                    || !Whole(maps, points, k, lead, SwingOutside(k.Before, k.Apex, k.After, best + wide, wide, SwingClearance))) break;
                most = wide;
            }
            if (most > 0) (swing ??= new())[k.First] = most;
        }
        return (room, swing);
    }

    // The limit on the inside comes from consecutive clear cuts, starting with the smallest.
    // Pricing may stop early. Only the probes on the final line grant room to steer.
    private static (float Best, float Shown) InsideRoom(ITripMaps maps, IReadOnlyList<Vector3> points, TurnCorner k,
        float available, float enough = float.PositiveInfinity)
    {
        var best = 0f;
        foreach (var cut in Tries)
        {
            var lead = Lead(k.Turn, cut);
            if (lead > available) break;
            if (!Whole(maps, points, k, lead, Curve(k.Before, k.Apex, k.After, cut))) break;
            best = cut;
            if (float.IsFinite(enough) && JoinedRoom(k, best + SafeCut) >= enough) break;
        }
        // A checked curve: the safe cut deeper still keeps inside the map's margin of it. A joined corner with none gets no unchecked
        // cut: the curve its way fits, up to the safe cut, checked on the map.
        var shown = best > 0 ? best + SafeCut : Safe(k);
        if (best <= 0 && k.First != k.Last)
        {
            var fits = MathF.Min(SafeCut, CutFor(k.Turn, available));
            if (fits >= LeastJoinedCut && Whole(maps, points, k, Lead(k.Turn, fits), Curve(k.Before, k.Apex, k.After, fits))) shown = fits;
        }
        return (best, shown);
    }

    // Both pricing and steering leave a stride to start the turn before the
    // follower passes the first bend of the group.
    internal static float JoinedLead(IReadOnlyList<Vector3> points, TurnCorner k, float leastCut, float reach, float speed)
        => MathF.Max(Flat(points[k.First] - k.Apex).Length() + reach, Lead(k.Turn, leastCut)) + speed * Trip.LateStrideSeconds;

    // A cut is measured across the incoming straight. At the middle of the curve the
    // distance between two cuts is larger by 1 / cos(half the turn). Project the
    // allowance onto that straight. A small cut checked on its own has no allowance.
    internal static float JoinedRoom(TurnCorner k, float room)
        => room <= SafeCut ? room : room - SafeCut + SafeCut * MathF.Cos(k.Turn / 2);

    /// <summary>
    /// Whether the mount has to stand still to turn at a corner of a finished leg, by what the shaping found for it and the trip's own order
    /// of tries: cut inside, swung out, then the inside curve that fits at the faster rate.
    /// </summary>
    internal static bool Stands(TripLeg leg, TurnCorner k, float speed)
    {
        if (k.Turn <= SharpCorner) return false;
        if (k.Turn > SharpestCurved) return true;
        var before = WayBefore(leg.Points, k, leg.Pinned);
        var after = WayAfter(leg.Points, k, leg.Pinned).Length;
        var room = leg.TurnRoom.TryGetValue(k.First, out var shown) ? shown : Safe(k);
        var most = MathF.Min(room, CutFor(k.Turn, MathF.Min(before, after)));
        if (leg.ShortcutBends.Contains(k.First + 1)) most = MathF.Min(most, JoinedRoom(k, room));
        var least = LeastCut(k.Turn, speed);
        if (least <= most) return false;
        if (k.Turn <= SwingMost && leg.TurnOut.TryGetValue(k.First, out var wide) && SwingFor(k.Turn, MathF.Max(room - SafeCut, 0), least, wide, before, after) != null) return false;
        return most <= 0 || PeakRate(k.Turn, most, speed) > FastestRate;
    }

    /// <summary>
    /// The smallest of <see cref="SwingTries"/>, at most <paramref name="wide"/>, that gives a turn its <paramref name="least"/> cut with the
    /// innermost point <paramref name="inside"/> deep, and the cut it makes; null where none does or its curve doesn't fit the way
    /// <paramref name="before"/> and <paramref name="after"/> the corner.
    /// </summary>
    internal static (float Cut, float Out)? SwingFor(float turn, float inside, float least, float wide, float before, float after)
    {
        foreach (var swing in SwingTries)
        {
            if (swing > wide + 1e-3f) break;
            if (inside + swing < least) continue;
            var lead = SwingLead(turn, inside + swing, swing);
            return lead <= after && lead <= before ? (inside + swing, swing) : null;
        }
        return null;
    }

    // Price a shortcut on the raw line. Swinging out or taking a tighter, faster turn
    // can still save time once the final approach is known.
    internal static bool FitsMovingTurn(ITripMaps maps, IReadOnlyList<Vector3> points, TurnCorner k, float speed)
    {
        var least = LeastCut(k.Turn, speed);
        var lead = JoinedLead(points, k, least, PathFollower.DefaultReach, speed);
        var cut = MathF.Max(least, CutFor(k.Turn, lead));
        var available = MathF.Min(WayBefore(points, k, TripLeg.NoPins), WayAfter(points, k, TripLeg.NoPins).Length);
        return lead <= available && JoinedRoom(k, InsideRoom(maps, points, k, available, cut).Shown) >= cut;
    }

    /// <summary>
    /// Whether a curve round a corner lies whole on walkable ground: from the way's point before its start to the one after its end
    /// (both on the ground already), <paramref name="lead"/> along the way either side of the corner's apex.
    /// </summary>
    private static bool Whole(ITripMaps maps, IReadOnlyList<Vector3> points, TurnCorner corner, float lead, IReadOnlyList<Vector3> curve)
    {
        var line = new List<Vector3>(curve.Count + 2) { points[Beyond(points, corner.First, -1, lead - Flat(corner.Apex - points[corner.First]).Length())] };
        foreach (var p in curve)
            if (Flat(p - line[^1]).LengthSquared() > 1e-4f) line.Add(p);
        var end = points[Beyond(points, corner.Last, +1, lead - Flat(points[corner.Last] - corner.Apex).Length())];
        if (Flat(end - line[^1]).LengthSquared() > 1e-4f) line.Add(end);
        return maps.GroundCurve(line, 0f) != null;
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
/// A corner to turn at (<see cref="RiddenTurn.CornerAt"/>): the way's corners from <paramref name="First"/> to <paramref name="Last"/> (by
/// index; one corner, or a wall's bevelled corner), turning by <paramref name="Turn"/> in all from the stretch out of
/// <paramref name="Before"/> to the stretch on to <paramref name="After"/>, which meet at <paramref name="Apex"/>.
/// </summary>
public readonly record struct TurnCorner(int First, int Last, Vector3 Before, Vector3 Apex, Vector3 After, float Turn);

/// <summary>
/// One eased curve being ridden (<see cref="RiddenTurn.Ride"/>): each frame the curve's own heading half a frame's step further
/// along than the nearest point (so the turn rate eases in and out as the profile does, whatever the frames and the speed do),
/// with a gentle pull back onto it where the character has drifted beside it (a long frame); it is left along the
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

    /// <param name="rate">How fast the steering may turn along it (radians a second): its peak turn rate and a quarter more.</param>
    public RiddenCurve(IReadOnlyList<Vector3> points, IReadOnlyList<float> headings, float rate = RiddenTurn.SteerRate)
    {
        if (points.Count < 2 || headings.Count != points.Count) throw new ArgumentException("A curve needs two points and a heading at each.", nameof(points));
        Rate = rate;
        this.points = points;
        this.headings = [.. headings];
        along = new float[points.Count];
        for (var i = 1; i < points.Count; i++) along[i] = along[i - 1] + Across(points[i - 1], points[i]);
    }

    /// <summary>The curve's points.</summary>
    public IReadOnlyList<Vector3> Points => points;

    /// <summary>How fast the steering may turn along it (radians a second).</summary>
    public float Rate { get; }

    /// <summary>Its end has been passed (or the character came away from it): the turn is over.</summary>
    public bool Done { get; private set; }

    /// <summary>
    /// The heading to steer along from <paramref name="at"/>: the curve's own, half of <paramref name="step"/> (the last frame's
    /// step) further along than the nearest point, pulled back towards the curve by what the character has drifted beside it.
    /// Null once it is done: its end passed, or less than a step of it left (the rate has eased out to next to nothing there).
    /// </summary>
    public float? Heading(Vector3 at, float step, bool followStride = false)
    {
        if (Done) return null;
        // The nearest point, from the piece last nearest on (the character only goes forwards along it).
        var best = float.MaxValue;
        var bestAlong = 0f;
        var bestSegment = segment;
        var nearest = points[segment];
        // On a short shortcut curve one stride can span more than six pieces. Keep looking
        // while the nearest piece is the last one tried, up to the end of this curve.
        for (var i = Math.Max(0, segment - 1); i < points.Count - 1; i++)
        {
            if (i >= segment + 6 && (!followStride || bestSegment < i - 1)) break;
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
