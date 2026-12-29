using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// How the character moves on foot, as measured with <c>/prov nav move</c> (2026-12-14, 170 tests at 112 fps, `.scratch/research/movement-model/findings.md`):
/// <list type="bullet">
/// <item>The velocity follows the held heading at once; letting go stops on the next frame. From standing the first motion
/// shows a frame after the input and the speed ramps linearly to full over <see cref="StartRamp"/>.</item>
/// <item>A jump crouches for <see cref="Crouch"/> (the input still steers and ramps the ground speed), then flies a parabola (<see cref="UpSpeed"/>,
/// <see cref="Gravity"/>) with the horizontal velocity of lift-off held to the landing: nothing pressed in the air changes it.</item>
/// <item>After touching down the character is locked in its landing for <see cref="LandingLock"/>; the next Jump is taken after it.</item>
/// </list>
/// The ground map's jump links use the same arc (<see cref="JumpSettings"/>, fixed so tiles don't change); these values steer.
/// </summary>
public sealed record MovementModel
{
    public static MovementModel Measured { get; } = new();

    public float RunSpeed { get; init; } = 6f;
    public float WalkSpeed { get; init; } = 2.4f;
    public float SprintSpeed { get; init; } = TripTimeModel.StartingSprintSpeed;
    /// <summary>From standing, the input shows this late (one frame at the measuring frame rate) before the ramp starts.</summary>
    public float StartLag { get; init; } = 0.005f;
    /// <summary>From standing, the time the speed takes to ramp linearly up to full, walking or running alike.</summary>
    public float StartRamp { get; init; } = 0.178f;
    /// <summary>From pressing Jump to the feet leaving the ground.</summary>
    public float Crouch { get; init; } = 0.082f;
    /// <summary>The flight keeps the ground speed of this long before lift-off (a frame at the measuring frame rate).</summary>
    public float LiftOffSample { get; init; } = 0.012f;
    public float UpSpeed { get; init; } = JumpSettings.UpSpeed;
    public float Gravity { get; init; } = JumpSettings.Gravity;
    /// <summary>Locked in the landing after touching down; a Jump pressed after it is taken.</summary>
    public float LandingLock { get; init; } = 0.07f;

    /// <summary>The top of a jump above its lift-off.</summary>
    public float Apex => UpSpeed * UpSpeed / (2 * Gravity);

    /// <summary>The seconds from lift-off until the falling feet come down to <paramref name="rise"/> above it; false above the apex.</summary>
    public bool TryFlightSeconds(float rise, out float seconds)
    {
        var d = UpSpeed * UpSpeed - 2 * Gravity * rise;
        seconds = d < 0 ? 0 : (UpSpeed + MathF.Sqrt(d)) / Gravity;
        return d >= 0;
    }

    /// <summary>
    /// How far across a walk at <paramref name="speed"/> goes on past an edge with ground <paramref name="depth"/> below it, before it can turn:
    /// the fall keeps the speed it began with, and the landing holds the character a moment longer.
    /// </summary>
    public float CarriedPast(float speed, float depth) => speed * (MathF.Sqrt(2 * MathF.Max(0, depth) / Gravity) + LandingLock);

    /// <summary>Where the feet are <paramref name="t"/> seconds after lift-off at <paramref name="liftOff"/> with the horizontal velocity <paramref name="across"/>.</summary>
    public Vector3 Feet(Vector3 liftOff, Vector3 across, float t)
        => liftOff + new Vector3(across.X * t, (UpSpeed - 0.5f * Gravity * t) * t, across.Z * t);

    /// <summary>The ground speed <paramref name="seconds"/> after forward is held from standing.</summary>
    public float SpeedAfter(float seconds, float top) => top * Math.Clamp((seconds - StartLag) / StartRamp, 0f, 1f);

    /// <summary>
    /// The horizontal speed a jump carries off the ground when forward was held <paramref name="lead"/> seconds before Jump,
    /// from standing: the crouch keeps ramping and the speed of the frame before lift-off is kept for the flight.
    /// </summary>
    public float LiftOffSpeed(float lead, float top) => SpeedAfter(lead + Crouch - LiftOffSample, top);

    /// <summary>The distance covered in <paramref name="seconds"/> after forward is held from standing.</summary>
    public float DistanceAfter(float seconds, float top)
    {
        var t = seconds - StartLag;
        if (t <= 0) return 0;
        return t <= StartRamp ? 0.5f * top * t * t / StartRamp : top * (t - 0.5f * StartRamp);
    }
}
