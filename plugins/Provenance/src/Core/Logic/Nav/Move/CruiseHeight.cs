using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// A long flight cruises a little higher than the lowest line the flight map allows, the last step of the humanising pass
/// (variation, so not in exact mode). A flight longer than <see cref="From"/> yalms is raised by one amount per trip, drawn
/// between <see cref="Least"/> and <see cref="Most"/> yalms (<see cref="Draw"/>, kept for the trip:
/// <see cref="TripVariation.Raise"/>). The take-off and its first corners and the corner over the landing (the leg's pinned
/// corners at its start and end) keep their heights: the raise grows from nothing after them and falls back to nothing
/// before the landing, along smooth ramps no steeper than <see cref="Slope"/>. A flight too short for both ramps at full
/// height gets one gentle hump instead. Over each piece the raise is limited by the free height above it
/// (<see cref="ITripMaps.FreeHeight"/>); where the full raise doesn't fit, the profile dips smoothly to what fits there (down
/// to none) and rises again, never stepping from piece to piece, and every raised piece is checked for clear flight
/// (<see cref="ITripMaps.AirTurnClear"/>) and for a climb the mount keeps up with (the measured climb, <see cref="TripTimeModel.ClimbDegrees"/>,
/// and the arcs' vertical limit, <see cref="WaypointTurns.MaxVerticalFraction"/>): a piece that fails either gets less room and the
/// profile is made again. A short flight may ramp steeper (<see cref="SteepSlope"/>). A flight planned from where the mount already
/// cruises raised starts at that height (<see cref="TripVariation.RaisedBy"/>), not from nothing.
/// </summary>
/// <remarks>
/// Only flights (no dives: <see cref="AirMode.Fly"/> legs) are raised; it moves points straight up only, so the arcs' and bows'
/// shapes seen from above stay as they were. Long pieces get points every <see cref="Chord"/> yalms so the ramps have a shape;
/// those left in a straight line are dropped again. On the planning thread: one free-height question per piece and one clear
/// check per raised piece and round (at most <see cref="Rounds"/>).
/// </remarks>
internal static class CruiseHeight
{
    /// <summary>Only a flight longer than this is raised (the owner's 100 yalms).</summary>
    public const float From = 100f;

    /// <summary>The raise is drawn between these (the owner's 3 to 15 yalms).</summary>
    public const float Least = 3f, Most = 15f;

    /// <summary>
    /// The ramps climb and descend at most this much per yalm along the way (1 in 5, about 11 degrees): about a third of the
    /// 30-degree climb the mount is first assumed to manage (<see cref="MoveMeasures"/>), so it flies the ramp at full speed,
    /// and the steering's pitch (eased at a gain of 4) lags it by a degree or two, far inside the 25 degrees past which the trip
    /// stops the mount to turn. Descending is held to the same.
    /// </summary>
    public const float Slope = 0.2f;

    /// <summary>
    /// A flight too short for both ramps at <see cref="Slope"/> may ramp up to this (1 in 3, about 18 degrees), so a flight of 120
    /// yalms can still rise about 12 yalms instead of 7.6: still well under the mount's climb (never more than
    /// <see cref="ClimbShare"/> of its measured climb's slope), so it keeps its speed.
    /// </summary>
    public const float SteepSlope = 1f / 3f;

    /// <summary>A ramp climbs at most this share of the slope of the mount's measured climb (0.6 of 30 degrees' slope: 0.35).</summary>
    public const float ClimbShare = 0.6f;

    /// <summary>A ramp is at least this long, so even the smallest raise grows gently (a bend of a few degrees per chord).</summary>
    public const float LeastRamp = 40f;

    /// <summary>Points are put on long pieces every this many yalms, so the ramps and dips have a shape to follow.</summary>
    public const float Chord = 10f;

    /// <summary>Where the raise has to give way (a ceiling), it falls and rises again no steeper than this per yalm.</summary>
    private const float Ease = 0.15f;

    /// <summary>The give-way is smoothed over this many yalms, so the profile bends gently there instead of kinking.</summary>
    private const float Smooth = 16f;

    /// <summary>The profile is made at most this many times while raised pieces fail their check.</summary>
    private const int Rounds = 5;

    /// <summary>The profile is worked out on a grid this fine along the way.</summary>
    private const float Grid = 1f;

    /// <summary>The trip's raise: kept from an earlier plan, else the first draw of its <see cref="TripStream.CruiseHeight"/> stream.</summary>
    public static float Draw(TripVariation variation)
        => variation.Raise is { } kept ? Math.Clamp(kept, Least, Most) : variation.Stream(TripStream.CruiseHeight).Between(Least, Most);

    /// <summary>
    /// A flight leg's points raised by up to <paramref name="amount"/> where it fits, its pinned points at their new indices, and
    /// how far each point was lifted; the same list (and no lifts) when nothing was raised.
    /// </summary>
    /// <param name="climbDegrees">The mount's measured climb: the ramps and every raised piece are held to it.</param>
    /// <param name="startAbove">
    /// How far the flight's start already lies above the lowest line (a re-plan in the air from a raised cruise): the flight map's
    /// new line starts at the mount, so it lies up to that much too high at first: as far as it lies above the straight line from the
    /// lowest line under its start to its end, measured point by point; the profile starts at that height instead of climbing another
    /// raise on top.
    /// </param>
    public static (IReadOnlyList<Vector3> Points, IReadOnlySet<int> Pinned, IReadOnlyList<float>? Lifts) Lift(ITripMaps maps, IReadOnlyList<Vector3> points,
        IReadOnlySet<int> pinned, float amount, float climbDegrees = TripTimeModel.StartingClimbDegrees, float startAbove = 0)
    {
        var climb = MathF.Tan(Math.Clamp(climbDegrees, TripTimeModel.LeastClimbDegrees, TripTimeModel.MostClimbDegrees) * MathF.PI / 180f);
        var steep = MathF.Min(SteepSlope, ClimbShare * climb);
        var slopes = (Gentle: MathF.Min(Slope, steep), Steep: steep);
        startAbove = Math.Clamp(float.IsFinite(startAbove) ? startAbove : 0, 0, MathF.Max(amount, 0));
        var n = points.Count;
        // The span raised: after the pinned corners at the start, up to those before the end (or the end itself).
        var first = 0;
        while (first + 1 < n - 1 && pinned.Contains(first + 1)) first++;
        var last = n - 1;
        while (last - 1 > first && pinned.Contains(last - 1)) last--;
        if (!Long(points, first, last) || !(amount > 0)) return (points, pinned, null);

        // The leg with points put on long pieces of the span: each with its original index (-1 for a new one).
        var way = new List<(Vector3 At, int Original)>(n + 16);
        for (var i = 0; i <= first; i++) way.Add((points[i], i));
        for (var i = first + 1; i <= last; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            var pieces = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(a, b) / Chord - 1e-4f));
            for (var k = 1; k < pieces; k++) way.Add((Vector3.Lerp(a, b, (float)k / pieces), -1));
            way.Add((b, i));
        }
        var lo = first;
        var hi = way.Count - 1;
        for (var i = last + 1; i < n; i++) way.Add((points[i], i));

        // Along the span, from its start, and the room over each piece (none where the map can't tell).
        var count = hi - lo + 1;
        var along = new float[count];
        for (var i = 1; i < count; i++) along[i] = along[i - 1] + Vector3.Distance(way[lo + i - 1].At, way[lo + i].At);
        var total = along[^1];
        // How far the flight map's new line still lies too high at each point (a re-plan in the air from a raised cruise): above the
        // straight line from the lowest line under the start (startAbove below it) to the span's end, at most startAbove.
        var above = new float[count];
        if (startAbove > 0)
        {
            // From the mount (the leg's start, before the pinned corners the span starts after).
            var before = 0f;
            for (var i = 1; i <= lo; i++) before += Vector3.Distance(way[i - 1].At, way[i].At);
            var (from, to) = (way[0].At.Y - startAbove, way[hi].At.Y);
            for (var i = 0; i < count; i++)
                above[i] = Math.Clamp(way[lo + i].At.Y - (from + (to - from) * (before + along[i]) / MathF.Max(before + total, 1e-4f)), 0, startAbove);
        }
        var room = new float[count - 1];
        for (var i = 0; i < room.Length; i++) room[i] = MathF.Max(0, maps.FreeHeight(way[lo + i].At, way[lo + i + 1].At) ?? 0);
        // A pinned point inside the span (a water crossing) keeps its height: the pieces either side have no room.
        for (var i = 1; i < count - 1; i++)
            if (way[lo + i].Original >= 0 && pinned.Contains(way[lo + i].Original))
            {
                room[i - 1] = 0;
                room[i] = 0;
            }

        float[]? raise = null;
        for (var round = 0; round < Rounds; round++)
        {
            raise = Profile(along, room, total, amount, slopes, startAbove, above);
            var failed = false;
            for (var i = 0; i < room.Length; i++)
            {
                var (ra, rb) = (raise[i], raise[i + 1]);
                if (ra <= 0 && rb <= 0) continue;
                var (a, b) = (way[lo + i].At, way[lo + i + 1].At);
                if (Steady(a, b, ra, rb, climb) && maps.AirTurnClear(a + Vector3.UnitY * ra, b + Vector3.UnitY * rb)) continue;
                failed = true;
                // Less room over that piece: half what was asked of it, and none in the last rounds.
                room[i] = round >= Rounds - 2 ? 0 : MathF.Min(room[i], MathF.Max(ra, rb) / 2);
            }
            if (!failed) break;
            if (round == Rounds - 1) raise = null;
        }
        if (raise == null) return (points, pinned, null);
        var any = false;
        foreach (var r in raise) any |= r > 0.01f;
        if (!any) return (points, pinned, null);

        // The raised leg; a new point left in a straight line between its neighbours is dropped again (its piece checked whole).
        var raised = new List<(Vector3 At, int Original, float Lift)>(way.Count);
        for (var i = 0; i < way.Count; i++)
        {
            var lift = i >= lo && i <= hi ? raise[i - lo] : 0;
            raised.Add((way[i].At + Vector3.UnitY * lift, way[i].Original, lift));
        }
        var kept = new List<(Vector3 At, int Original, float Lift)>(raised.Count) { raised[0] };
        for (var i = 1; i < raised.Count - 1; i++)
        {
            var (at, original, _) = raised[i];
            if (original < 0 && Beside(at, kept[^1].At, raised[i + 1].At) < 0.01f && maps.AirTurnClear(kept[^1].At, raised[i + 1].At)) continue;
            kept.Add(raised[i]);
        }
        kept.Add(raised[^1]);

        var result = new List<Vector3>(kept.Count);
        var lifts = new List<float>(kept.Count);
        var moved = new HashSet<int>();
        foreach (var (at, original, lift) in kept)
        {
            if (original >= 0 && pinned.Contains(original)) moved.Add(result.Count);
            result.Add(at);
            lifts.Add(lift);
        }
        return (result, moved, lifts);
    }

    /// <summary>
    /// Whether a raised piece is still flown at full speed: it climbs no steeper than the mount's climb (<paramref name="climb"/>,
    /// as a slope) and neither climbs nor dives steeper than the arcs' vertical limit, or no steeper than the piece already did
    /// before it was raised (the flight map's own line is flown as found).
    /// </summary>
    private static bool Steady(Vector3 a, Vector3 b, float ra, float rb, float climb)
    {
        var across = Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
        var own = b.Y - a.Y;
        var rise = own + rb - ra;
        var length = MathF.Sqrt(across * across + rise * rise);
        var ownLength = MathF.Sqrt(across * across + own * own);
        if (length < 1e-4f) return true;
        if (MathF.Abs(rise) > MathF.Max(WaypointTurns.MaxVerticalFraction * length, MathF.Abs(own) * length / MathF.Max(ownLength, 1e-4f)) + 1e-3f) return false;
        return rise <= MathF.Max(climb * across, own) + 1e-3f;
    }

    /// <summary>Whether the span from <paramref name="first"/> to <paramref name="last"/> is long enough to raise anything on.</summary>
    private static bool Long(IReadOnlyList<Vector3> points, int first, int last)
    {
        var length = 0f;
        for (var i = first + 1; i <= last; i++) length += Vector3.Distance(points[i - 1], points[i]);
        return length > 2 * Chord;
    }

    /// <summary>
    /// The raise at each point of the span (0 at both ends): the ramps' target, less a smooth give-way wherever a piece has less
    /// room than the target asks.
    /// </summary>
    private static float[] Profile(float[] along, float[] room, float total, float amount, (float Gentle, float Steep) slopes, float startAbove, float[] above)
    {
        var slope = total >= 2 * Ramp(amount, slopes.Gentle) ? slopes.Gentle : slopes.Steep;
        var startShare = amount > 0 ? startAbove / amount : 0;
        var cells = Math.Max(1, (int)MathF.Ceiling(total / Grid));
        var step = total / cells;
        // On the grid: the target, and how far it must give way (the room of the piece each grid point lies on, the lesser
        // of both at a point between two).
        var target = new float[cells + 1];
        var give = new float[cells + 1];
        var piece = 0;
        for (var g = 0; g <= cells; g++)
        {
            var s = g * step;
            // Above the flight map's new line: the wanted height over the lowest line, less what that new line still lies too high there.
            target[g] = MathF.Max(0, amount * Envelope(s, total, amount, slope, startShare) - Interpolated(along, above, s));
            while (piece < room.Length - 1 && along[piece + 1] < s) piece++;
            var free = room[piece];
            if (piece + 1 < room.Length && MathF.Abs(along[piece + 1] - s) <= step) free = MathF.Min(free, room[piece + 1]);
            if (piece > 0 && MathF.Abs(along[piece] - s) <= step) free = MathF.Min(free, room[piece - 1]);
            give[g] = MathF.Max(0, target[g] - free);
        }
        // The give-way spread so it never changes faster than Ease per yalm (the least such that covers it), widened by half the
        // smoothing window and averaged over it: still covering it everywhere, now bending gently.
        for (var g = 1; g <= cells; g++) give[g] = MathF.Max(give[g], give[g - 1] - Ease * step);
        for (var g = cells - 1; g >= 0; g--) give[g] = MathF.Max(give[g], give[g + 1] - Ease * step);
        var half = Math.Max(1, (int)MathF.Round(Smooth / 2 / step));
        var widened = new float[cells + 1];
        for (var g = 0; g <= cells; g++)
        {
            var most = 0f;
            for (var m = Math.Max(0, g - half); m <= Math.Min(cells, g + half); m++) most = MathF.Max(most, give[m]);
            widened[g] = most;
        }
        var smooth = new float[cells + 1];
        for (var g = 0; g <= cells; g++)
        {
            var sum = 0f;
            var seen = 0;
            for (var m = g - half; m <= g + half; m++)
            {
                sum += widened[Math.Clamp(m, 0, cells)];
                seen++;
            }
            smooth[g] = sum / seen;
        }
        // At each point of the span, from the grid round it.
        var raise = new float[along.Length];
        for (var i = 1; i < along.Length - 1; i++)
        {
            var at = along[i] / step;
            var g = Math.Clamp((int)MathF.Floor(at), 0, cells - 1);
            var t = at - g;
            var value = (target[g] - smooth[g]) * (1 - t) + (target[g + 1] - smooth[g + 1]) * t;
            raise[i] = MathF.Max(0, value);
        }
        return raise;
    }

    /// <summary>A value given at points <paramref name="along"/> the span, at <paramref name="s"/> yalms along it (straight between them).</summary>
    private static float Interpolated(float[] along, float[] values, float s)
    {
        if (s <= along[0]) return values[0];
        for (var i = 1; i < along.Length; i++)
            if (s <= along[i]) return values[i - 1] + (values[i] - values[i - 1]) * (s - along[i - 1]) / MathF.Max(along[i] - along[i - 1], 1e-4f);
        return values[^1];
    }

    /// <summary>
    /// The share of the raise at <paramref name="s"/> yalms along a span of <paramref name="total"/>: a sin^2 ramp up over the
    /// ramp's length, the full raise, a ramp down; or, on a span too short for both, one sin^2 hump as high as
    /// <see cref="Slope"/> allows. Zero slope at both ends and where the ramps meet the middle.
    /// </summary>
    internal static float Envelope(float s, float total, float amount, float slope = Slope, float startShare = 0)
    {
        if (s >= total) return 0;
        if (s <= 0) return startShare;
        var ramp = Ramp(amount, slope);
        if (total >= 2 * ramp)
        {
            // Up from where the flight starts (nothing, or the height it already has), then down to nothing at the end.
            var up = s >= ramp ? 1 : startShare + (1 - startShare) * Square(MathF.Sin(MathF.PI / 2 * s / ramp));
            var down = total - s >= ramp ? 1 : Square(MathF.Sin(MathF.PI / 2 * (total - s) / ramp));
            return MathF.Min(up, down);
        }
        // One hump: its steepest slope (peak times pi over its length) held to the slope; from a raised start, that height eases
        // away to nothing under it (level at both ends).
        var peak = MathF.Min(1, slope * total / MathF.PI / amount);
        var hump = peak * Square(MathF.Sin(MathF.PI * s / total));
        return MathF.Max(hump, startShare * Square(MathF.Cos(MathF.PI / 2 * s / total)));
    }

    /// <summary>A ramp's length for this raise at this slope (never under <see cref="LeastRamp"/>).</summary>
    private static float Ramp(float amount, float slope) => MathF.Max(LeastRamp, amount * MathF.PI / (2 * slope));

    private static float Square(float v) => v * v;

    /// <summary>How far <paramref name="p"/> lies from the straight line from <paramref name="a"/> to <paramref name="b"/>.</summary>
    private static float Beside(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var t = Math.Clamp(Vector3.Dot(p - a, ab) / MathF.Max(ab.LengthSquared(), 1e-8f), 0f, 1f);
        return Vector3.Distance(p, a + ab * t);
    }
}
