using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>A fitted jump arc: launch speed up, gravity and speed across, with the fit's worst error (metres).</summary>
internal readonly record struct JumpArc(float VerticalSpeed, float Gravity, float HorizontalSpeed, float Error)
{
    public double TakeoffSeconds { get; init; }
    public Vector2 TakeoffPosition { get; init; }

    /// <summary>Seconds in the air to land <paramref name="rise"/> above the takeoff; false when the arc can't reach it.</summary>
    public bool TryFlightSeconds(float rise, out float seconds)
    {
        var discriminant = VerticalSpeed * VerticalSpeed - 2f * Gravity * rise;
        // Recorded heights and fitted apexes differ by centimetres: an apex landing must not become impossible over that.
        var reachable = Gravity > 0f && discriminant >= -2f * Gravity * 0.05f;
        seconds = reachable ? (VerticalSpeed + MathF.Sqrt(MathF.Max(0f, discriminant))) / Gravity : 0f;
        return reachable && seconds > 0f;
    }

    /// <summary>
    /// Fits y = a + b t + c t² to the airborne frames. The free intercept removes the jump flag's latency; the launch speed
    /// comes from the apex, so no exact takeoff frame is assumed. Grounded startup and landing-animation frames are dropped;
    /// a collision or steering (a bent path, an error over 0.12) rejects the fit.
    /// </summary>
    public static bool TryFit(IReadOnlyList<JumpSample> samples, float launchHeight, out JumpArc arc)
    {
        arc = default;
        samples = samples.SkipWhile(s => s.Position.Y <= launchHeight + 0.05f).ToArray();
        if (samples.Count > 0)
        {
            var end = samples.Count - 1;
            var belowApex = samples.Max(s => s.Position.Y) > samples[^1].Position.Y + 0.08f;
            while (end > 0 && (Vector3.Distance(samples[end - 1].Position, samples[^1].Position) <= 0.02f
                               || belowApex && MathF.Abs(samples[end - 1].Position.Y - samples[^1].Position.Y) <= 0.02f))
                end--;
            if (samples[^1].Seconds - samples[end].Seconds >= 0.04) samples = samples.Take(end).ToArray();
        }
        if (samples.Count < 6 || samples[^1].Seconds - samples[0].Seconds < 0.2) return false;

        var sums = new double[5];
        var heights = new double[3];
        var start = samples[0].Seconds;
        foreach (var sample in samples)
        {
            var t = sample.Seconds - start;
            var power = 1d;
            for (var i = 0; i < sums.Length; i++)
            {
                sums[i] += power;
                if (i < heights.Length) heights[i] += sample.Position.Y * power;
                power *= t;
            }
        }
        var m = new double[3, 4];
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++) m[row, column] = sums[row + column];
            m[row, 3] = heights[row];
        }
        for (var column = 0; column < 3; column++)
        {
            var divisor = m[column, column];
            if (Math.Abs(divisor) < 1e-9) return false;
            for (var i = column; i < 4; i++) m[column, i] /= divisor;
            for (var row = 0; row < 3; row++)
            {
                if (row == column) continue;
                var factor = m[row, column];
                for (var i = column; i < 4; i++) m[row, i] -= factor * m[column, i];
            }
        }
        double a = m[0, 3], b = m[1, 3], c = m[2, 3];
        var gravity = -2d * c;
        var apexRise = a - b * b / (4d * c) - launchHeight;
        if (!double.IsFinite(apexRise) || gravity is < 1d or > 100d || apexRise is < 0.2d or > 5d) return false;

        var error = 0d;
        var first = samples[0];
        var last = samples[^1];
        var duration = last.Seconds - first.Seconds;
        var horizontal = new Vector2(last.Position.X - first.Position.X, last.Position.Z - first.Position.Z);
        foreach (var sample in samples)
        {
            var t = sample.Seconds - start;
            error = Math.Max(error, Math.Abs(sample.Position.Y - (a + b * t + c * t * t)));
            var expected = new Vector2(first.Position.X, first.Position.Z) + horizontal * (float)(t / duration);
            error = Math.Max(error, Vector2.Distance(expected, new Vector2(sample.Position.X, sample.Position.Z)));
        }
        if (error > 0.12d) return false;

        var verticalSpeed = Math.Sqrt(2d * gravity * apexRise);
        var takeoffOffset = (verticalSpeed - b) / (2d * c);
        arc = new JumpArc((float)verticalSpeed, (float)gravity, horizontal.Length() / (float)duration, (float)error)
        {
            TakeoffSeconds = start + takeoffOffset,
            TakeoffPosition = new Vector2(first.Position.X, first.Position.Z) + horizontal * (float)(takeoffOffset / duration),
        };
        return true;
    }
}

/// <summary>
/// What this climb has learned about jumping: the median arc of the last twelve clean flights and how air speed and startup
/// travel grow with the run-up, so a recorded route's later jumps press Jump where the landing range fits.
/// </summary>
internal sealed class JumpTrajectory
{
    private readonly Queue<(JumpArc Arc, float RunUp, float StartupTravel)> observations = new();
    private JumpArc fittedArc;
    private JumpLaunchModel launchModel = new([]);

    public int Count => observations.Count;

    public bool Observe(IReadOnlyList<JumpSample> samples, JumpSample launch, float runUpMeters, out JumpArc arc)
    {
        if (!JumpArc.TryFit(samples, launch.Position.Y, out arc) || runUpMeters < 0f || arc.HorizontalSpeed < 0.2f) return false;
        var delay = arc.TakeoffSeconds - launch.Seconds;
        var startupTravel = Vector2.Distance(new Vector2(launch.Position.X, launch.Position.Z), arc.TakeoffPosition);
        if (delay is < -0.03 or > 0.25 || startupTravel > 2f) return false;
        observations.Enqueue((arc, runUpMeters, startupTravel));
        if (observations.Count > 12) observations.Dequeue();
        var values = observations.ToArray();
        fittedArc = new JumpArc(Median(values.Select(v => v.Arc.VerticalSpeed)), Median(values.Select(v => v.Arc.Gravity)), 0f, 0f);
        launchModel = new JumpLaunchModel(observations.Select(v => new JumpLaunchObservation(v.RunUp, v.Arc.HorizontalSpeed, v.StartupTravel)));
        return true;
    }

    public bool CanReachHeight(float rise) => Count < 2 || fittedArc.TryFlightSeconds(rise, out _);

    /// <summary>The landing range (startup travel plus flight) of a jump pressed after this run-up; false until two flights are known.</summary>
    public bool TryRange(float runUpMeters, float rise, out float range)
    {
        range = 0f;
        if (observations.Count < 2 || runUpMeters < 0f || !fittedArc.TryFlightSeconds(rise, out var seconds)
            || !launchModel.TryPredict(runUpMeters, out var airSpeed, out var startup)) return false;
        range = startup + airSpeed * seconds;
        return airSpeed > 0f && float.IsFinite(range);
    }

    private static float Median(IEnumerable<float> values)
    {
        var ordered = values.Order().ToArray();
        return ordered[ordered.Length / 2];
    }
}

internal readonly record struct JumpLaunchObservation(float RunUp, float Speed, float StartupTravel);

/// <summary>
/// Air speed and startup travel against run-up, as intercept + slope × √run-up (from rest, speed grows about with the square
/// root of distance). The acceleration is fitted below the top speed and capped separately; it never extrapolates far.
/// </summary>
internal sealed class JumpLaunchModel
{
    private readonly float minimumRunUp;
    private readonly float maximumRunUp;
    private readonly Line speed;
    private readonly Line startup;
    private readonly float speedCap = float.PositiveInfinity;
    private readonly bool ready;

    public JumpLaunchModel(IEnumerable<JumpLaunchObservation> observations)
    {
        var points = observations.GroupBy(v => MathF.Round(v.RunUp / 0.02f))
            .Select(g => new JumpLaunchObservation(Median(g.Select(v => v.RunUp)), Median(g.Select(v => v.Speed)), Median(g.Select(v => v.StartupTravel))))
            .OrderBy(v => v.RunUp).ToArray();
        if (points.Length < 2) return;
        minimumRunUp = points[0].RunUp;
        maximumRunUp = points[^1].RunUp;
        var maximumSpeed = points.Max(v => v.Speed);
        var accelerating = points.Where(v => v.Speed < maximumSpeed - 0.25f).ToArray();
        if (!TryFit(accelerating, v => v.Speed, out speed) && !TryFit(points, v => v.Speed, out speed)) return;
        // A cap only when the fastest jump is slower than the acceleration fit: otherwise it was still accelerating.
        if (speed.At(maximumRunUp) > points[^1].Speed + 0.25f) speedCap = maximumSpeed;
        ready = TryFit(points, v => v.StartupTravel, out startup);
    }

    public bool TryPredict(float runUp, out float airSpeed, out float startupTravel)
    {
        airSpeed = startupTravel = 0f;
        if (!ready || runUp < 0f || runUp < minimumRunUp - 0.1f || runUp > maximumRunUp + 0.15f) return false;
        airSpeed = MathF.Min(speedCap, speed.At(runUp));
        startupTravel = MathF.Max(0f, startup.At(runUp));
        return airSpeed > 0f && float.IsFinite(airSpeed) && float.IsFinite(startupTravel);
    }

    private static bool TryFit(JumpLaunchObservation[] points, Func<JumpLaunchObservation, float> value, out Line line)
    {
        var slopes = new List<float>();
        for (var i = 0; i < points.Length; i++)
            for (var j = i + 1; j < points.Length; j++)
                if (points[j].RunUp - points[i].RunUp >= 0.03f)
                    slopes.Add((value(points[j]) - value(points[i])) / (MathF.Sqrt(points[j].RunUp) - MathF.Sqrt(points[i].RunUp)));
        line = default;
        if (slopes.Count == 0) return false;
        // Startup travel can be constant: a tiny negative slope from noise must not discard the model.
        var slope = MathF.Max(0f, Median(slopes));
        line = new Line(slope, Median(points.Select(p => value(p) - slope * MathF.Sqrt(p.RunUp))));
        return true;
    }

    private readonly record struct Line(float Slope, float Intercept)
    {
        public float At(float runUp) => Intercept + Slope * MathF.Sqrt(runUp);
    }

    private static float Median(IEnumerable<float> values)
    {
        var ordered = values.Order().ToArray();
        var middle = ordered.Length / 2;
        return ordered.Length % 2 == 0 ? (ordered[middle - 1] + ordered[middle]) * 0.5f : ordered[middle];
    }
}
