using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Nav.Climb;

/// <summary>The solid ground a climb is planned on: one tile's <see cref="ExactGround"/>, or several joined.</summary>
internal interface IClimbGround
{
    /// <summary>Closest dry walkable surface within <paramref name="tolerance"/> of the point's height, with room to stand.</summary>
    bool Floor(Vector3 at, float tolerance, out float height);
    /// <summary>The upright body clears every solid, padded by the movement between two checks.</summary>
    bool Clear(Vector3 feet, float horizontalPad, float verticalPad);
    /// <summary>Every dry walkable surface with room to stand in the column under the point, lowest first.</summary>
    void Floors(float x, float z, List<float> heights);
    /// <summary>Whether the ground is known under this point; outside it every check fails.</summary>
    bool Covers(float x, float z);
}

/// <summary>
/// How a jump is taken: from standing (Jump pressed with the heading, or a timed moment after it: the lead), or after getting
/// up to a walk or a run.
/// </summary>
internal enum JumpGait : byte { Stand, Walk, Run }

/// <summary>Why a jump was refused; <see cref="None"/> when it holds.</summary>
internal enum JumpRefusal : byte
{
    None,
    /// <summary>The run-up or the flight leaves the known ground.</summary>
    OffField,
    /// <summary>No straight floor to get up to speed on.</summary>
    RunUp,
    /// <summary>The floor ends before the feet leave it, counting a late press.</summary>
    TakeOff,
    /// <summary>The head meets a roof, or the body is caught where it can neither go on nor rise.</summary>
    Blocked,
    /// <summary>The feet come down where the character can't stand.</summary>
    NoLanding,
    /// <summary>No floor within the deepest drop allowed.</summary>
    TooDeep,
    /// <summary>An early or a late press lands somewhere else than the planned one.</summary>
    Unsteady,
}

/// <summary>
/// A proved jump. <see cref="Press"/> is where Jump is pressed, <see cref="LiftOff"/> where the feet leave the ground and
/// <see cref="Landing"/> where they touch down, all for a press on time. <see cref="Slack"/> is how much further the landing
/// floor reaches past the touchdowns of the earliest and the latest press, the smaller end.
/// </summary>
internal readonly record struct JumpProof(JumpRefusal Refusal, Vector3 Press, Vector3 LiftOff, Vector3 Landing, float Seconds, float Slack)
{
    public static JumpProof Refused(JumpRefusal why) => new(why, default, default, default, 0, 0);
}

/// <summary>
/// Proves one jump with <see cref="MovementModel"/>. The heading is held from the start to the touchdown. A wall in the way
/// stops the body but not the held speed: the character slides up the face and goes on once clear (grindless's Bokairo climb
/// has a standing jump against a 1.56 yalm face that lands 0.57 yalms on). Each jump is proved for what may happen at the
/// slowest frame the run allows: a moving press goes on the frame nearest its point, so up to half a frame's travel early or
/// late, and a standing jump keeps the ground speed of the frame before lift-off, which is slower the longer that frame is.
/// The jump holds only when every case takes off from the floor and comes down on the same landing. Time is stepped in
/// seconds, never in frames.
/// </summary>
internal static class ClimbJump
{
    /// <summary>The flight is checked this many seconds apart.</summary>
    public const float TimeStep = 0.02f;
    /// <summary>How far off the planned heading the character may go, in degrees; the landing must hold on either side.</summary>
    public const float HeadingError = 2f;
    /// <summary>The deepest drop a jump may come down, in yalms: the map's walk-off limit.</summary>
    public const float MaxDrop = 6f;
    /// <summary>A landing must be supported this far round the feet: the character stands with its middle close to a lip.</summary>
    public const float Footing = 0.2f;
    /// <summary>
    /// A body standing or walking is checked from this far above its feet: the character steps over anything lower, such as
    /// a kerb. In the air the whole body counts.
    /// </summary>
    public const float Step = 0.3f;
    private const float Probe = 0.1f;
    /// <summary>
    /// How far over the falling feet a lip ahead may be met and still be landed on: the rounded bottom rides up over its
    /// corner (grindless lands rises up to 1.86 against the measured apex of 1.80; Bokairo leg 36 needs 0.033). A guess until
    /// the highest ledge a jump lands on is measured in game; a ledge 0.2 over the apex must stay out of reach (0.043).
    /// </summary>
    public const float RideOver = 0.04f;

    /// <summary>For NavLab only: told each flight step and why a flight ended. Never set in game.</summary>
    internal static Action<string>? Trace { get; set; }

    /// <summary>Room for a body standing or walking at the point, above what it steps over.</summary>
    public static bool Room(IClimbGround ground, Vector3 feet) => Body(ground, feet, 0, 0);

    /// <summary>
    /// The body clears every solid from <see cref="Step"/> above the feet to the top of the head, padded by the movement
    /// between two checks: the whole body moved up by half a step and shortened by half a step at either end.
    /// </summary>
    private static bool Body(IClimbGround ground, Vector3 feet, float horizontalPad, float verticalPad)
        => ground.Clear(feet + new Vector3(0, Step / 2, 0), horizontalPad, verticalPad - Step / 2);

    /// <summary>
    /// The feet are supported at the point, a little way ahead and on either side, and the body has room. Nothing is asked
    /// behind: a character whose middle is over a ledge's lip settles onto it.
    /// </summary>
    public static bool Footed(IClimbGround ground, GroundSettings settings, Vector3 at, Vector3 heading)
        => ground.Floor(at, settings.AgentClimb, out _) && ground.Floor(at + heading * Footing, settings.AgentClimb, out _)
           && Supported(ground, settings, at, new Vector3(-heading.Z, 0, heading.X) * Footing) && Room(ground, at);

    private readonly record struct Case(float Press, float Crouch, float Speed);

    /// <param name="lead">
    /// For <see cref="JumpGait.Stand"/>: the seconds forward is held from standing before Jump is pressed. Zero presses both
    /// together; a lead is taken on the first frame at or after it, so up to a frame later, and leaves the ground at a speed
    /// between a standing jump's and a run's.
    /// </param>
    public static JumpProof Prove(IClimbGround ground, GroundSettings settings, MovementModel model, Vector3 start, Vector3 heading, JumpGait gait, float frame,
        float lead = 0)
    {
        heading = Vector3.Normalize(heading with { Y = 0 });
        if (!ground.Covers(start.X, start.Z)) return JumpProof.Refused(JumpRefusal.OffField);
        if (!ground.Floor(start, settings.AgentClimb, out start.Y) || !Room(ground, start)) return JumpProof.Refused(JumpRefusal.RunUp);

        Case[] cases;
        float press, before;
        if (gait == JumpGait.Stand)
        {
            // From standing: the run-up of the lead, the crouch ramping on, and the speed of the frame before lift-off, which
            // is slower the longer that frame is. A lead may be taken a frame late.
            var top = model.RunSpeed;
            Case Pressed(float held, float sample) => new(model.DistanceAfter(held, top), model.DistanceAfter(held + model.Crouch, top) - model.DistanceAfter(held, top),
                model.SpeedAfter(held + model.Crouch - sample, top));
            press = model.DistanceAfter(lead, top);
            var slowest = MathF.Max(frame, model.LiftOffSample);
            cases = lead <= 0
                ? [Pressed(0, model.LiftOffSample), Pressed(0, slowest)]
                : [Pressed(lead, model.LiftOffSample), Pressed(lead, slowest), Pressed(lead + frame, model.LiftOffSample)];
            before = lead + model.Crouch;
        }
        else
        {
            var top = gait == JumpGait.Run ? model.RunSpeed : model.WalkSpeed;
            press = model.DistanceAfter(model.StartLag + model.StartRamp, top);
            var crouch = top * model.Crouch;
            var window = top * frame / 2;
            cases = [new(press, crouch, top), new(press - window, crouch, top), new(press + window, crouch, top)];
            before = model.StartLag + model.StartRamp + model.Crouch;
        }

        var proofs = new JumpProof[cases.Length];
        for (var i = 0; i < cases.Length; i++)
        {
            var (pressed, why) = Advance(ground, settings, start, heading, cases[i].Press);
            if (why != JumpRefusal.None) return JumpProof.Refused(why == JumpRefusal.TakeOff && cases[i].Press <= press ? JumpRefusal.RunUp : why);
            (var liftOff, why) = Advance(ground, settings, pressed, heading, cases[i].Crouch);
            if (why != JumpRefusal.None) return JumpProof.Refused(why);
            Trace?.Invoke($"case {i}: press {cases[i].Press:0.00} crouch {cases[i].Crouch:0.00} speed {cases[i].Speed:0.00}, lift-off {liftOff.X:0.00},{liftOff.Y:0.00},{liftOff.Z:0.00}");
            proofs[i] = Flight(ground, settings, model, pressed, liftOff, heading, cases[i].Speed);
            Trace?.Invoke($"case {i}: {proofs[i].Refusal} at {proofs[i].Landing.X:0.00},{proofs[i].Landing.Y:0.00},{proofs[i].Landing.Z:0.00}");
            if (proofs[i].Refusal != JumpRefusal.None) return proofs[i];
        }
        var planned = proofs[0];
        var furthest = planned.Landing;
        var nearest = planned.Landing;
        foreach (var proof in proofs)
        {
            if (MathF.Abs(proof.Landing.Y - planned.Landing.Y) > settings.CellHeight + 0.01f) return JumpProof.Refused(JumpRefusal.Unsteady);
            if (Vector3.Dot(proof.Landing - furthest, heading) > 0) furthest = proof.Landing;
            if (Vector3.Dot(proof.Landing - nearest, heading) < 0) nearest = proof.Landing;
        }
        var slack = MathF.Min(Reach(ground, settings, furthest, heading), Reach(ground, settings, nearest, -heading));
        return planned with { Seconds = before + planned.Seconds + model.LandingLock, Slack = slack };
    }

    /// <summary>
    /// Walks on along a heading for a distance on the same storey. A wall stops the feet where they are (the character
    /// keeps pressing into it); the floor ending is a refusal.
    /// </summary>
    private static (Vector3 At, JumpRefusal Why) Advance(IClimbGround ground, GroundSettings settings, Vector3 from, Vector3 heading, float distance)
    {
        var at = from;
        for (var d = MathF.Min(Probe, distance); d > 0;)
        {
            var next = at + heading * d;
            next.Y = at.Y;
            if (!ground.Covers(next.X, next.Z)) return (at, JumpRefusal.OffField);
            if (!ground.Floor(next, settings.AgentClimb, out next.Y)) return (at, JumpRefusal.TakeOff);
            if (!Room(ground, next with { Y = MathF.Max(at.Y, next.Y) })) return (at, JumpRefusal.None);
            at = next;
            distance -= d;
            d = MathF.Min(Probe, distance);
        }
        return (at, JumpRefusal.None);
    }

    /// <summary>
    /// The flight from lift-off to the first floor met on the way down. The feet go on along the heading where the body has
    /// room and only rise or fall where a wall holds them; a roof over a held body ends the jump.
    /// </summary>
    private static JumpProof Flight(IClimbGround ground, GroundSettings settings, MovementModel model, Vector3 press, Vector3 liftOff, Vector3 heading, float speed)
    {
        var apex = model.UpSpeed / model.Gravity;
        model.TryFlightSeconds(-MaxDrop, out var end);
        var at = liftOff;
        var travel = 0f;
        float Height(float t) => liftOff.Y + (model.UpSpeed - 0.5f * model.Gravity * t) * t;
        for (var t = 0f; t < end;)
        {
            var next = MathF.Min(end, t + TimeStep);
            float high = Height(t), low = Height(next), step = speed * (next - t);
            var ahead = at + heading * step;
            if (!ground.Covers(ahead.X, ahead.Z)) return JumpProof.Refused(JumpRefusal.OffField);
            if (next > apex)
            {
                // Coming down: touch down ahead if the way there is clear, else where the wall holds the feet. A walkable
                // surface up to a step over the feet counts ahead when nothing solid is in the way and it reaches on behind
                // the middle: it never stops the body, so feet that flew level under a slope rising ahead step onto it. A lip
                // with nothing behind it counts only within RideOver of the feet: the rounded bottom rides over its corner.
                var band = (high + low) * 0.5f;
                var tolerance = (high - low) * 0.5f + 0.001f;
                var mid = Vector3.Lerp(at, ahead, 0.5f);
                var reach = high + Step;
                if (ground.Floor(ahead with { Y = (reach + low) * 0.5f }, (reach - low) * 0.5f + 0.001f, out var floor)
                    && (floor <= high + RideOver
                        ? ground.Clear(mid with { Y = (MathF.Max(high, floor) + floor) * 0.5f }, step / 2, (MathF.Max(high, floor) - floor) * 0.5f)
                        : ground.Floor((ahead - heading * 2 * Footing) with { Y = floor }, Step, out _) && ground.Clear(mid with { Y = band }, step / 2, tolerance)))
                {
                    // Where along this step the falling feet meet the floor; at its end for a floor over them.
                    var part = step;
                    if (floor <= high && model.TryFlightSeconds(floor - liftOff.Y, out var touch))
                        part = step * Math.Clamp((touch - t) / (next - t), 0f, 1f);
                    return Landing(ground, settings, model, press, liftOff, (at + heading * part) with { Y = floor }, heading, travel + part);
                }
                if (Trace != null)
                {
                    var under = ground.Floor(at with { Y = band }, tolerance, out var f1);
                    var front = ground.Floor(ahead with { Y = (reach + low) * 0.5f }, (reach - low) * 0.5f + 0.001f, out var f2);
                    Trace($"  band {low:0.000}-{high:0.000}: floor here {(under ? f1.ToString("0.000") : "-")}, ahead {(front ? f2.ToString("0.000") : "-")}");
                }
                if (ground.Floor(at with { Y = band }, tolerance, out floor) && ground.Clear(at with { Y = (high + floor) * 0.5f }, 0, (high - floor) * 0.5f))
                    return Landing(ground, settings, model, press, liftOff, at with { Y = floor }, heading, travel);
            }
            var pad = MathF.Abs(high - low) * 0.5f;
            if (ground.Clear(Vector3.Lerp(at, ahead, 0.5f) with { Y = (high + low) * 0.5f }, step / 2, pad))
            {
                at = ahead;
                travel += step;
                Trace?.Invoke($"t {next:0.00} on to {at.X:0.00},{low:0.00},{at.Z:0.00}");
            }
            else if (!ground.Clear(at with { Y = (high + low) * 0.5f }, 0, pad))
            {
                Trace?.Invoke($"t {next:0.00} blocked at {at.X:0.00},{low:0.00},{at.Z:0.00}");
                return JumpProof.Refused(JumpRefusal.Blocked);
            }
            else Trace?.Invoke($"t {next:0.00} held at {at.X:0.00},{low:0.00},{at.Z:0.00}");
            at.Y = low;
            t = next;
        }
        return JumpProof.Refused(JumpRefusal.TooDeep);
    }

    /// <summary>A touchdown the character can stand on, also with the heading a little off.</summary>
    private static JumpProof Landing(IClimbGround ground, GroundSettings settings, MovementModel model, Vector3 press, Vector3 liftOff, Vector3 landing,
        Vector3 heading, float travel)
    {
        var side = new Vector3(-heading.Z, 0, heading.X);
        var off = side * (Footing + MathF.Sin(HeadingError * MathF.PI / 180) * travel);
        if (!Footed(ground, settings, landing, heading) || !Supported(ground, settings, landing, off))
            return JumpProof.Refused(JumpRefusal.NoLanding);
        model.TryFlightSeconds(landing.Y - liftOff.Y, out var seconds);
        return new JumpProof(JumpRefusal.None, press, liftOff, landing, seconds, 0);
    }

    /// <summary>Floor at the point and at either end of an offset from it, within a step of its height.</summary>
    private static bool Supported(IClimbGround ground, GroundSettings settings, Vector3 at, Vector3 offset)
        => ground.Floor(at, settings.AgentClimb, out _) && ground.Floor(at + offset, settings.AgentClimb, out _) && ground.Floor(at - offset, settings.AgentClimb, out _);

    /// <summary>How far the floor under a touchdown reaches on in one direction past its footing, up to a yalm.</summary>
    private static float Reach(IClimbGround ground, GroundSettings settings, Vector3 landing, Vector3 direction)
    {
        for (var d = 0.1f; d <= 1f; d += 0.1f)
            if (!ground.Floor(landing + direction * (Footing + d), settings.AgentClimb, out var y) || MathF.Abs(y - landing.Y) > settings.AgentClimb)
                return d - 0.1f;
        return 1f;
    }
}
