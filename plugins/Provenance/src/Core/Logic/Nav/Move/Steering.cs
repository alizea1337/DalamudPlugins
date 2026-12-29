using System;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>How fast a heading may change, in radians per second, and how much it wanders.</summary>
/// <param name="MaxTurn">The fastest turn (a sharp corner, an about-turn).</param>
/// <param name="MinTurn">The slowest turn while any is left to make, so the last degree doesn't take forever.</param>
/// <param name="Gain">A turn runs at this times the angle still to turn, per second, between the two.</param>
/// <param name="Wobble">How far the heading drifts either side of the wanted one, in radians (a hand isn't a ruler).</param>
/// <param name="Sustained">
/// The turn rate it keeps up through a long turn without falling behind the way (radians per second): what the corner arcs
/// are sized by (<see cref="WaypointTurns.Radius"/>). The fastest turn is for snapping round; in a long turn the rate is
/// <see cref="Gain"/> times how far the heading lags, so this is the rate at a lag small enough that the character stays on
/// the arc's chords. Chosen from the steering itself, not measured in game; a starting value to tune.
/// </param>
public readonly record struct SteerLimits(float MaxTurn, float MinTurn, float Gain, float Wobble, float Sustained)
{
    private const float Deg = MathF.PI / 180f;

    /// <summary>
    /// A long turn on foot or on the ground: 90 degrees a second (a lag of about 13 degrees at the gain of 7): a radius of
    /// 3.8 yalms running at 6 yalms a second, 7.6 riding at 12.
    /// </summary>
    public const float OnFootSustainedDegrees = 90f;

    /// <summary>
    /// A long turn in the air: 45 degrees a second, a radius of 25 yalms at 20 yalms a second.
    /// </summary>
    public const float FlyingSustainedDegrees = 45f;

    /// <summary>On foot or riding on the ground: up to 300 degrees a second.</summary>
    public static SteerLimits OnFoot => new(300 * Deg, 40 * Deg, 7f, 1.5f * Deg, OnFootSustainedDegrees * Deg);

    /// <summary>In the air or under water: wider, calmer turns.</summary>
    public static SteerLimits Flying => new(150 * Deg, 25 * Deg, 4f, 1.5f * Deg, FlyingSustainedDegrees * Deg);
}

/// <summary>
/// Turns the heading the character is steered along towards the one the path wants, at a limited rate that eases off
/// as it comes round (smooth turns, no snapping, no overshoot), with a slow small wander on top. Pitch (flying, diving)
/// is eased the same way. One per trip; fed every frame.
/// </summary>
public sealed class Steering
{
    /// <summary>A frame longer than this (a hitch) turns no further than this would.</summary>
    private const float LongestFrame = 0.2f;
    private readonly SteerLimits limits;
    private readonly bool wobble;
    private readonly Random rng;
    private float heading;
    private float pitch;
    private float drift;
    private float driftTarget;
    private float driftLeft;

    public Steering(SteerLimits limits, int seed, bool wobble = true)
    {
        this.limits = limits;
        this.wobble = wobble;
        rng = new Random(seed);
    }

    /// <summary>Starts from where the character faces now, level.</summary>
    public void Reset(float facing, float pitchNow = 0f)
    {
        heading = Heading.Wrap(facing);
        pitch = pitchNow;
        drift = driftTarget = driftLeft = 0;
    }

    /// <summary>One frame: the heading and pitch to steer along now.</summary>
    /// <param name="turnRate">
    /// Turn the heading at this rate (radians per second) instead of the limits' (0: the limits'): a ridden sharp corner turned
    /// in early (<see cref="Trip"/>), at the rate that keeps the curve inside the way's corridor.
    /// </param>
    public (float Heading, float Pitch) Step(float desiredHeading, float desiredPitch, float dt, float turnRate = 0)
    {
        dt = Math.Clamp(dt, 0f, LongestFrame);
        var left = Heading.Wrap(desiredHeading - heading);
        var turn = turnRate > 0 ? MathF.Sign(left) * MathF.Min(MathF.Abs(left), turnRate * dt) : Toward(left, dt);
        heading = Heading.Wrap(heading + turn);
        pitch += Toward(desiredPitch - pitch, dt);
        return Wander(dt);
    }

    /// <summary>One frame of a mount in the air, which goes along the way it is told at once: straight along that way, the slow wander on top.</summary>
    public (float Heading, float Pitch) Straight(float desiredHeading, float desiredPitch, float dt)
    {
        (heading, pitch) = (Heading.Wrap(desiredHeading), desiredPitch);
        return Wander(Math.Clamp(dt, 0f, LongestFrame));
    }

    private (float Heading, float Pitch) Wander(float dt)
    {
        if (!wobble) return (heading, pitch);

        // The wander: a new small offset every one to three seconds, eased into.
        driftLeft -= dt;
        if (driftLeft <= 0)
        {
            driftLeft = 1f + (float)rng.NextDouble() * 2f;
            driftTarget = ((float)rng.NextDouble() * 2f - 1f) * limits.Wobble;
        }
        drift += Math.Clamp(driftTarget - drift, -limits.Wobble * dt, limits.Wobble * dt);
        return (Heading.Wrap(heading + drift), pitch);
    }

    /// <summary>How far to turn this frame of <paramref name="left"/> still to turn.</summary>
    private float Toward(float left, float dt)
    {
        var size = MathF.Abs(left);
        if (size < 1e-6f) return 0;
        var rate = Math.Clamp(size * limits.Gain, limits.MinTurn, limits.MaxTurn);
        return MathF.Sign(left) * MathF.Min(size, rate * dt);
    }
}
