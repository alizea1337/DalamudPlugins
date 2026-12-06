using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>
/// A line a ground search keeps away from (the first way of a trip, when a second one is looked for). Two costs, only ever added
/// (a step costs at least its length), so the search's straight-line estimate never overshoots and it still finds the cheapest way
/// under them. The search steps from polygon to polygon and weighs each step between the middles of their shared edges, which on the
/// map's large open polygons lie far from the way actually walked, so a cost by distance alone barely touches it: every step through a
/// polygon the line runs through (<see cref="Samples"/>, the line's faded ends left out) costs <see cref="Factor"/> times its length on
/// top, which turns the search to the polygons beside or round an obstacle. Then a step near the line costs more, the more the nearer
/// (weighed along it every <see cref="Sample"/> yalms, within <see cref="Width"/>, at most <see cref="Factor"/> times its length on
/// top), fading out towards the line's ends, which every way shares. Immutable: many searches may share one.
/// </summary>
public sealed class AvoidLine
{
    /// <summary>Within this far of the line (across) a step costs more, the most on it (starting value: well past the 3 yalms a second way may share).</summary>
    public const float Width = 8f;
    /// <summary>
    /// On the line a step costs this many times its length on top of its length. Tuned on real zones (navlab secondroutes, December 2026,
    /// .scratch/route-choice/real-zone-second-routes.md): at the starting value 4 the search kept clear of the first way's whole length,
    /// a street or more away, its second ways a median 15 to 47 % slower and mostly outside the leeway; at 1 they take the other side of
    /// what the first went round (a median 7 to 16 % slower, still sharing a median 5 to 22 % with the first), and about twice as many
    /// are inside the leeway in Tuliyollal and Heritage Found.
    /// </summary>
    public const float Factor = 1f;
    /// <summary>Within this far of the line's ends nothing is added, rising to full over as far again; at most this share of the line's length.</summary>
    public const float Fade = 5f, FadeShare = 0.1f;
    /// <summary>A point more than this above or below the line is on another floor: nothing is added.</summary>
    public const float OtherFloor = 3f;
    /// <summary>A step's cost is weighed at points this far apart along it.</summary>
    public const float Sample = 2f;
    /// <summary>The line is kept to at most this many corners (evenly picked), so a step's cost is quick to weigh.</summary>
    public const int MostCorners = 65;

    private readonly Vector3[] points;
    private readonly float[] along;
    private readonly float length;
    private readonly float fade;
    private readonly Vector3 low, high;

    public AvoidLine(IReadOnlyList<Vector3> line)
    {
        points = Thin(line);
        along = new float[points.Length];
        for (var i = 1; i < points.Length; i++) along[i] = along[i - 1] + Vector3.Distance(points[i - 1], points[i]);
        length = points.Length > 0 ? along[^1] : 0;
        fade = MathF.Min(Fade, FadeShare * length);
        low = high = points.Length > 0 ? points[0] : Vector3.Zero;
        foreach (var p in points)
        {
            low = Vector3.Min(low, p);
            high = Vector3.Max(high, p);
        }
    }

    /// <summary>The corners it keeps away from.</summary>
    public IReadOnlyList<Vector3> Points => points;

    /// <summary>
    /// Points along the line every <see cref="Sample"/> yalms, its faded ends left out (every way passes there): the polygons under them
    /// are the ones it runs through.
    /// </summary>
    public IEnumerable<Vector3> Samples()
    {
        if (points.Length < 2) yield break;
        var from = MathF.Max(fade, 0);
        for (var d = from; d <= length - from; d += Sample)
        {
            var i = 1;
            while (i < points.Length - 1 && along[i] < d) i++;
            var span = along[i] - along[i - 1];
            yield return span < 1e-4f ? points[i] : Vector3.Lerp(points[i - 1], points[i], (d - along[i - 1]) / span);
        }
    }

    /// <summary>What a step from <paramref name="from"/> to <paramref name="to"/> costs on top of its length, in yalms (never below 0).</summary>
    public float Extra(Vector3 from, Vector3 to)
    {
        if (points.Length < 2) return 0;
        // A step nowhere near the line costs nothing more: one look at the boxes.
        var (least, most) = (Vector3.Min(from, to), Vector3.Max(from, to));
        if (least.X > high.X + Width || most.X < low.X - Width || least.Z > high.Z + Width || most.Z < low.Z - Width
            || least.Y > high.Y + OtherFloor || most.Y < low.Y - OtherFloor)
            return 0;
        var step = Vector3.Distance(from, to);
        if (step < 1e-4f) return 0;
        var pieces = Math.Max(1, (int)MathF.Ceiling(step / Sample));
        var piece = step / pieces;
        var extra = 0f;
        for (var k = 0; k < pieces; k++)
            extra += Weight(Vector3.Lerp(from, to, (k + 0.5f) / pieces)) * piece;
        return Factor * extra;
    }

    /// <summary>How near the line a point is, from 1 on it to 0 at <see cref="Width"/> across, faded towards the line's ends.</summary>
    internal float Weight(Vector3 p)
    {
        var best = float.MaxValue;
        var at = 0f;
        for (var i = 1; i < points.Length; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            var ab = new Vector2(b.X - a.X, b.Z - a.Z);
            var lengthSquared = ab.LengthSquared();
            var t = lengthSquared < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(new Vector2(p.X - a.X, p.Z - a.Z), ab) / lengthSquared, 0, 1);
            var on = Vector3.Lerp(a, b, t);
            if (MathF.Abs(p.Y - on.Y) > OtherFloor) continue;
            var across = Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(on.X, on.Z));
            if (across >= best) continue;
            best = across;
            at = along[i - 1] + t * (along[i] - along[i - 1]);
        }
        if (best >= Width) return 0;
        var near = 1 - best / Width;
        if (fade <= 0) return near;
        var fromEnd = MathF.Min(at, length - at);
        return near * Math.Clamp((fromEnd - fade) / fade, 0, 1);
    }

    private static Vector3[] Thin(IReadOnlyList<Vector3> line)
    {
        if (line.Count <= MostCorners)
        {
            var all = new Vector3[line.Count];
            for (var i = 0; i < line.Count; i++) all[i] = line[i];
            return all;
        }
        var kept = new Vector3[MostCorners];
        for (var i = 0; i < MostCorners; i++) kept[i] = line[(int)MathF.Round(i * (line.Count - 1) / (float)(MostCorners - 1))];
        return kept;
    }
}
