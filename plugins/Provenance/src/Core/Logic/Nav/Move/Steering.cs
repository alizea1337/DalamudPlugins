using System;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>How fast a heading may change, in radians per second, and how much it wanders.</summary>
/// <param name="MaxTurn">The fastest turn (a sharp corner, an about-turn).</param>
/// <param name="MinTurn">The slowest turn while any is left to make, so the last degree doesn't take forever.</param>
/// <param name="Gain">A turn runs at this times the angle still to turn, per second, between the two.</param>
/// <param name="Wobble">How far the heading drifts either side of the wanted one, in radians (a hand isn't a ruler).</param>
public readonly record struct SteerLimits(float MaxTurn, float MinTurn, float Gain, float Wobble)
{
    private const float Deg = MathF.PI / 180f;

    /// <summary>On foot or riding on the ground: up to 300 degrees a second.</summary>
    public static SteerLimits OnFoot => new(300 * Deg, 40 * Deg, 7f, 1.5f * Deg);

    /// <summary>In the air or under water: wider, calmer turns.</summary>
    public static SteerLimits Flying => new(150 * Deg, 25 * Deg, 4f, 1.5f * Deg);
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
    public (float Heading, float Pitch) Step(float desiredHeading, float desiredPitch, float dt)
    {
        dt = Math.Clamp(dt, 0f, LongestFrame);
        heading = Heading.Wrap(heading + Toward(Heading.Wrap(desiredHeading - heading), dt));
        pitch += Toward(desiredPitch - pitch, dt);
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
