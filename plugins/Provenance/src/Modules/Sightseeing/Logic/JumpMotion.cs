using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Modules.Sightseeing.Logic;

// Ported from grindless autosightseeinglog's jump controller (with its author's written permission). These decisions use
// observations of the character, never a "movement finished": a ground walk can end in midair.

/// <summary>One frame of the character: where it is, whether the game counts it as off the ground, and when (seconds).</summary>
internal readonly record struct JumpSample(Vector3 Position, bool Airborne, double Seconds);

/// <summary>Ground speed from frame positions, with an estimate for the next frame.</summary>
internal sealed class JumpVelocity(JumpSample initial)
{
    private JumpSample previous = initial;
    private float previousAverage;
    private double previousDuration;

    public float Speed { get; private set; }
    public float NextSpeed { get; private set; }

    public void Add(JumpSample sample)
    {
        var duration = sample.Seconds - previous.Seconds;
        if (duration <= 0d) return;
        var average = JumpPosition.Across(sample.Position, previous.Position) / (float)duration;
        // Displacement over a frame is the frame's average velocity, not the velocity at its end.
        var acceleration = previousDuration > 0d ? (average - previousAverage) / (float)((duration + previousDuration) / 2d) : 0f;
        Speed = MathF.Max(0f, average + acceleration * (float)duration / 2f);
        NextSpeed = MathF.Max(0f, Speed + acceleration * (float)duration);
        previous = sample;
        previousAverage = average;
        previousDuration = duration;
    }
}

/// <summary>Settled: on the ground and within 2 cm for 0.15 s (rejects brief flag gaps and sliding).</summary>
internal sealed class JumpGrounding
{
    private JumpSample? anchor;

    public bool Check(JumpSample sample)
    {
        if (sample.Airborne || anchor is not { } previous || Vector3.Distance(previous.Position, sample.Position) > 0.02f)
        {
            anchor = sample.Airborne ? null : sample;
            return false;
        }
        return sample.Seconds - previous.Seconds >= 0.15;
    }
}

internal enum RunUpDecision { Continue, Jump, Fell, Overshot, TimedOut, OffLine, NoLaunchWindow }

internal enum FlightDecision { WaitingForTakeoff, Flying, Touchdown, Missed, NeverTookOff, TimedOut }

/// <summary>The run-ups' average frame time: below 40 fps a frame of full-speed running covers over twice the run-up slack.</summary>
internal sealed class JumpFrameRate
{
    private const double SlowFrameSeconds = 0.025;
    private double seconds;
    private int frames;

    public double AverageSeconds => frames > 0 ? seconds / frames : 0d;
    public bool IsSlow => AverageSeconds > SlowFrameSeconds;

    public void Add(double frameSeconds)
    {
        seconds += frameSeconds;
        frames++;
    }
}

/// <summary>
/// The run-up of one jump, from where it starts towards the landing: when to press Jump, and when to refuse (fell off,
/// carried past the run-up or the floor ahead, drifted off the line, never got going).
/// </summary>
internal sealed class JumpRunUp(Vector3 from, Vector3 target, float meters, double startedAt, float slope = 0f)
{
    public const float SlackMeters = 0.08f;
    private const float MinimumRoomScanMeters = 2f;
    // The fastest logged run-up (8.1 m/s) covers 0.4 m in a 50 ms frame; the rest is the floor scan's step and end margin.
    private const float RoomScanPastRunUpMeters = 0.5f;
    public const double Limit = 1.5;
    private readonly Vector2 direction = Direction(from, target);

    /// <summary>How far ahead to scan the floor: a scan shorter than the run-up would veto a run-up the floor supports.</summary>
    public static float RoomScanMeters(float runUpMeters) => MathF.Max(MinimumRoomScanMeters, runUpMeters + RoomScanPastRunUpMeters);

    public Vector3 From => from;

    /// <summary>Still on the ground of the run-up (a recorded roof approach may descend along its measured slope).</summary>
    public bool Supports(JumpSample sample)
    {
        if (sample.Airborne) return false;
        var along = Vector2.Dot(new Vector2(sample.Position.X - from.X, sample.Position.Z - from.Z), direction);
        var floorHeight = from.Y + along * slope;
        return sample.Position.Y >= floorHeight - 0.15f && (slope == 0f || sample.Position.Y <= floorHeight + 0.15f);
    }

    /// <param name="predictedRange">The landing range if Jump were pressed now (calibrated recorded routes only).</param>
    /// <param name="nextRange">The same for the next frame, plus that frame's travel.</param>
    /// <param name="safeMeters">The floor ahead the scan found, when it could see it.</param>
    /// <param name="nextTravel">The ground the next frame is expected to cover.</param>
    /// <param name="frameTravel">The ground a steady frame covers now.</param>
    public RunUpDecision Check(JumpSample sample, float? predictedRange = null, float? nextRange = null, float? safeMeters = null,
        float nextTravel = 0f, float frameTravel = 0f)
    {
        if (!Supports(sample)) return RunUpDecision.Fell;
        var offset = new Vector2(sample.Position.X - from.X, sample.Position.Z - from.Z);
        var along = Vector2.Dot(offset, direction);
        var beside = MathF.Abs(offset.X * direction.Y - offset.Y * direction.X);
        if (beside > SlackMeters) return RunUpDecision.OffLine;
        var limit = predictedRange.HasValue ? safeMeters ?? meters + SlackMeters : MathF.Min(safeMeters ?? float.MaxValue, meters + SlackMeters);
        if (along > limit) return RunUpDecision.Overshot;
        if (predictedRange is { } range)
        {
            var remaining = JumpPosition.Across(sample.Position, target);
            var error = range - remaining;
            if (error > 0.25f) return RunUpDecision.Overshot;
            // The nearer of this frame and the estimated next one: waiting for the threshold always adds a frame of speed.
            if (MathF.Abs(error) <= 0.25f && (error >= 0f || nextRange is { } next && MathF.Abs(error) <= MathF.Abs(next - remaining)))
                return RunUpDecision.Jump;
            if (along >= limit - 0.02f) return RunUpDecision.NoLaunchWindow;
        }
        else if (along >= meters || along > 0f && nextTravel > 0f && along + nextTravel >= meters && meters - along <= EarlySlack(frameTravel)
                 && MathF.Abs(along - meters) <= MathF.Abs(along + nextTravel - meters))
        {
            return RunUpDecision.Jump;
        }
        return sample.Seconds - startedAt >= Limit ? RunUpDecision.TimedOut : RunUpDecision.Continue;
    }

    // Once a frame covers over twice the slack, the nearer of two frames can be more than the slack short. Only the short side
    // follows the frame: a run-up carried long launches faster and overshoots ledges, one cut short barely slows.
    private static float EarlySlack(float frameTravel) => MathF.Max(SlackMeters, frameTravel * 0.5f);

    private static Vector2 Direction(Vector3 from, Vector3 target)
    {
        var line = new Vector2(target.X - from.X, target.Z - from.Z);
        return line.LengthSquared() > 0f ? Vector2.Normalize(line) : Vector2.Zero;
    }
}

/// <summary>One jump (or drop) after Jump was pressed: takeoff, flight, first contact, or a miss.</summary>
internal sealed class JumpFlight(Vector3 from, Vector3 target, double startedAt, bool allowDescendingStartup = false)
{
    public const double Limit = 8;
    public Vector3? Takeoff { get; private set; }
    public Vector3? Touchdown { get; private set; }
    public float Apex { get; private set; } = from.Y;
    public bool RoseFromLaunch => Apex > from.Y + 0.1f;

    public FlightDecision Check(JumpSample sample)
    {
        Apex = MathF.Max(Apex, sample.Position.Y);
        // The jump flag comes before the feet leave; on a recorded downhill launch they can still descend in those frames.
        // The allowance ends on ascent, a larger drop or a quarter second; it never excuses a miss after the apex.
        var descendingStartup = allowDescendingStartup && sample.Seconds - startedAt <= 0.25
            && sample.Position.Y >= from.Y - 0.4f && Apex <= from.Y + 0.1f;
        if (sample.Airborne) Takeoff ??= sample.Position;
        if (Takeoff is null)
        {
            if (!descendingStartup && sample.Position.Y < from.Y - 0.15f) return FlightDecision.Missed;
            return sample.Seconds - startedAt >= 0.75 ? FlightDecision.NeverTookOff : FlightDecision.WaitingForTakeoff;
        }
        if (!sample.Airborne)
        {
            Touchdown ??= sample.Position;
            return FlightDecision.Touchdown;
        }
        // Below the landing and coming down: stop steering into the wall or across a lower roof.
        if (!descendingStartup && sample.Position.Y < target.Y - 0.6f && Apex > sample.Position.Y + 0.1f) return FlightDecision.Missed;
        return sample.Seconds - startedAt >= Limit ? FlightDecision.TimedOut : FlightDecision.Flying;
    }
}

/// <summary>Where the character stands against the route's points.</summary>
internal static class JumpPosition
{
    public const float AlignMeters = 0.12f;

    public static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    public static bool OnPoint(Vector3 position, Vector3 target, float across, float height = 0.3f)
        => Across(position, target) <= across && MathF.Abs(position.Y - target.Y) <= height;

    /// <summary>
    /// A recorded landing off its point is walked onto it, except a settled landing whose next step is a walk (the walk
    /// positions the character for the next takeoff anyway).
    /// </summary>
    public static bool NeedsLandingAlignment(Vector3 position, Vector3 target, bool recorded, JumpStep? nextStep, float tolerance = AlignMeters)
        => recorded && !OnPoint(position, target, tolerance)
        && !(tolerance >= AlignMeters && nextStep is { Jumps: false, Drops: false } && OnPoint(position, target, 0.5f));

    /// <summary>A hop onto a slope that settled at one of the walk points after it (never past another jump); -1 if none.</summary>
    public static int FollowingWalkLeg(JumpRoute route, int jumpedLeg, Vector3 position, bool airborne)
    {
        if (airborne || jumpedLeg < 0 || jumpedLeg >= route.Length || !route[jumpedLeg].Jumps && !route[jumpedLeg].Drops) return -1;
        var nearest = -1;
        var distance = float.MaxValue;
        for (var leg = jumpedLeg + 1; leg < route.Length && !route[leg].Jumps && !route[leg].Drops; leg++)
        {
            var candidate = Vector3.DistanceSquared(position, route[leg].Point);
            if (candidate < distance && OnPoint(position, route[leg].Point, 0.35f))
            {
                nearest = leg;
                distance = candidate;
            }
        }
        return nearest;
    }

    /// <summary>The nearest point already visited (up to <paramref name="lastAllowedLeg"/>) the character stands on; -1 if none.</summary>
    public static int NearestLeg(JumpRoute route, Vector3 position, bool airborne, int lastAllowedLeg)
    {
        if (airborne) return -1;
        var nearest = -1;
        var distance = float.MaxValue;
        for (var leg = 0; leg <= Math.Min(lastAllowedLeg, route.Length - 1); leg++)
        {
            var point = route[leg].Point;
            if (!OnPoint(position, point, route.Recorded ? 0.35f : 0.5f)) continue;
            var candidate = Vector3.DistanceSquared(position, point);
            if (candidate < distance)
            {
                nearest = leg;
                distance = candidate;
            }
        }
        return nearest;
    }
}

internal static class JumpTrace
{
    /// <summary>At most 25 evenly spread samples, always the first and the last.</summary>
    public static IEnumerable<JumpSample> Summarize(IReadOnlyList<JumpSample> samples)
    {
        var count = Math.Min(25, samples.Count);
        for (var index = 0; index < count; index++) yield return samples[index * (samples.Count - 1) / Math.Max(1, count - 1)];
    }
}
