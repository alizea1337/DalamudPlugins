using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// How a finished way looks to somebody who watches it being walked: where the character has to stand still, how many sharp corners it
/// has and how much it turns. <see cref="RouteChoice"/> compares ways by it once their ends are placed and their corners are shaped.
/// Seen from above; a slope is no turn.
/// </summary>
/// <param name="Stops">Links taken, jumps lined up for, and corners the character stands still at to turn.</param>
/// <param name="Corners">Turns of <see cref="CornerLeast"/> degrees or more gathered within <see cref="CornerSpan"/> yalms.</param>
/// <param name="Weighted">
/// All the turning in degrees, a turn drawn out over a long stretch counting down to a quarter: each change of direction counts
/// 0.25 + 0.75 x (the turning within half a yalm either side of it, <see cref="FullTurn"/> degrees at most, over that) times.
/// </param>
public readonly record struct WayShape(int Stops, int Corners, float Weighted)
{
    public override string ToString()
        => string.Create(CultureInfo.InvariantCulture, $"finished with {Stops} stops, {Corners} corners, turning {Weighted:0}");

    internal const float CornerLeast = 20, CornerSpan = 2, FullTurn = 40;
    /// <summary>The way is looked at every this many yalms.</summary>
    private const float Sample = 0.25f;
    private const int Beside = (int)(0.5f / Sample), Span = (int)(CornerSpan / Sample);
    /// <summary>A bend under this many degrees is the noise of a drawn line.</summary>
    private const float Noise = 0.5f;

    internal static WayShape Of(TripPlan plan, TripRequest request, ITripMaps maps)
    {
        int stops = 0, corners = 0;
        var weighted = 0f;
        var ridden = TripTimeModel.MountedOn(plan, request);
        var speed = (plan.Times ?? TripTimeModel.Starting).RideSpeed;
        var line = new List<Vector3>();
        for (var i = 0; i < plan.Legs.Count; i++)
        {
            var leg = plan.Legs[i];
            // Carried by a link: nothing is walked there, and the way starts afresh behind it.
            if (leg.Kind == LegKind.Link)
            {
                stops++;
                Look();
                continue;
            }
            if (leg is { Kind: LegKind.Crossing, Crossing.Kind: LinkKind.Jump }) stops++;
            if (leg.Kind == LegKind.Walk) stops += ridden[i] ? RiddenStops(maps, leg, speed) : FootStops(leg.Points);
            line.AddRange(leg.Points);
        }
        Look();
        return new WayShape(stops, corners, weighted);

        void Look()
        {
            var turns = Turns(line);
            line.Clear();
            for (var i = 0; i < turns.Count; i++)
            {
                var near = 0f;
                for (var k = Math.Max(0, i - Beside); k <= Math.Min(turns.Count - 1, i + Beside); k++) near += MathF.Abs(turns[k]);
                weighted += MathF.Abs(turns[i]) * (0.25f + 0.75f * MathF.Min(1, near / FullTurn));
            }
            corners += CornersIn(turns);
        }
    }

    /// <summary>The corners a runner pauses at (<see cref="Trip.SharpCorner"/>).</summary>
    private static int FootStops(IReadOnlyList<Vector3> points)
    {
        var stops = 0;
        for (var c = 1; c < points.Count - 1; c++)
            if (RiddenTurn.TurnAt(points[c - 1], points[c], points[c + 1]) > Trip.SharpCorner) stops++;
        return stops;
    }

    /// <summary>The corners a mount stands still at: too sharp for any curve, or with no room for one at its speed.</summary>
    private static int RiddenStops(ITripMaps maps, TripLeg leg, float speed)
    {
        var stops = 0;
        for (var c = 1; c < leg.Points.Count - 1; c++)
        {
            // The trip makes no moving turn at a pinned corner.
            if (leg.Pinned.Contains(c) && RiddenTurn.TurnAt(leg.Points[c - 1], leg.Points[c], leg.Points[c + 1]) > RiddenTurn.SharpCorner) stops++;
            if (RiddenTurn.CornerAt(leg.Points, c, leg.Pinned) is not { } corner) continue;
            c = corner.Last;
            if (corner.Turn > RiddenTurn.SharpCorner && (corner.Turn > RiddenTurn.SharpestCurved || !RiddenTurn.FitsMovingTurn(maps, leg.Points, corner, speed))) stops++;
        }
        return stops;
    }

    /// <summary>The change of direction at every sample of a line, in degrees, to one side positive.</summary>
    private static List<float> Turns(List<Vector3> points)
    {
        var turns = new List<float>();
        Vector2? before = null, last = null;
        void Add(Vector2 p)
        {
            if (before is { } a && last is { } b)
            {
                var (d, e) = (b - a, p - b);
                turns.Add(MathF.Atan2(d.X * e.Y - d.Y * e.X, Vector2.Dot(d, e)) * 180 / MathF.PI);
            }
            (before, last) = (last, p);
        }
        if (points.Count == 0) return turns;
        Add(new(points[0].X, points[0].Z));
        var left = Sample;
        for (var i = 1; i < points.Count; i++)
        {
            Vector2 a = new(points[i - 1].X, points[i - 1].Z), b = new(points[i].X, points[i].Z);
            var length = Vector2.Distance(a, b);
            var at = left;
            for (; at <= length; at += Sample) Add(Vector2.Lerp(a, b, at / length));
            left = at - length;
        }
        return turns;
    }

    /// <summary>Bends to one side that follow each other within the span are one curve; it is a corner when its sharpest two yalms turn enough.</summary>
    private static int CornersIn(List<float> turns)
    {
        var corners = 0;
        for (var i = 0; i < turns.Count; i++)
        {
            if (MathF.Abs(turns[i]) < Noise) continue;
            var (first, last, side) = (i, i, MathF.Sign(turns[i]));
            for (var k = i + 1; k < turns.Count && k - last <= Span; k++)
            {
                if (MathF.Abs(turns[k]) < Noise) continue;
                if (MathF.Sign(turns[k]) != side) break;
                last = k;
            }
            var most = 0f;
            for (var from = first; from <= last; from++)
            {
                var sum = 0f;
                for (var k = from; k <= Math.Min(last, from + Span); k++) sum += MathF.Abs(turns[k]);
                most = MathF.Max(most, sum);
            }
            if (most >= CornerLeast) corners++;
            i = last;
        }
        return corners;
    }
}
