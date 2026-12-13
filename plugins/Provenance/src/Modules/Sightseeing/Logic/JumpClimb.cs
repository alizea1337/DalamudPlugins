using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>The collision questions a climb asks, answered by rays in the game (fakes in the tests).</summary>
internal interface IJumpGround
{
    /// <summary>The walkable floor ahead along the run-up, up to <paramref name="scanMeters"/>; null when the floor under the start can't be seen.</summary>
    float? RunUpRoom(Vector3 from, Vector3 target, float scanMeters, float slope);

    /// <summary>The floor of a short walk on one level (at most 2 across, 0.3 up or down).</summary>
    JumpFloorPath InspectWalk(Vector3 from, Vector3 to);

    /// <summary>The walkable floor within 0.4 of a height, never a different roof or the street below.</summary>
    Vector3? FloorNear(Vector3 expected);

    /// <summary>Nothing solid between two points, at knee and chest height.</summary>
    bool Clear(Vector3 from, Vector3 to);
}

/// <summary>One frame of the character, read fresh by the run.</summary>
/// <param name="Seconds">A steady clock, in seconds.</param>
/// <param name="SpeedBuff">Sprint or Peloton is on: a run-up would be faster than the recording.</param>
/// <param name="Inside">The character stands in the vista's volume.</param>
/// <param name="Facing">The character's rotation (radians, the game's).</param>
internal readonly record struct JumpSeen(Vector3 Position, bool Airborne, double Seconds, bool Mounted, bool SpeedBuff, bool Inside, float Facing = 0)
{
    public JumpSample Sample => new(Position, Airborne, Seconds);
}

internal enum JumpMove { None, Run, Walk }

/// <summary>
/// What to do this frame: steer along <see cref="Heading"/> at a pace (or hold still), press Jump, get off the mount, or turn the
/// character to face <see cref="Heading"/> on the spot (<see cref="Face"/>: the input is seen from the character's rotation, so
/// a step that starts facing away would back-pedal).
/// </summary>
internal readonly record struct JumpOrder(JumpMove Move, float Heading = 0, bool PressJump = false, bool Dismount = false, bool Face = false)
{
    public static readonly JumpOrder Hold = new(JumpMove.None);
}

/// <summary>How a climb ended. <see cref="IntoFailed"/>: the top was reached but the walk into the vista's spot failed (a fall, a
/// stall, the time ran out). <see cref="Mounted"/>: the character got on a mount once on foot (the player's doing).</summary>
internal enum JumpEnd { None, Top, LegFailed, TooManyMisses, Stranded, NeedsEntrance, CantDismount, TookTooLong, IntoFailed, Mounted }

/// <summary>
/// The climb up a recorded jump puzzle, one frame at a time: walk each walk step, face and run up each jump, press Jump at
/// the right moment, watch the flight, check the landing and correct it at walking pace, retrace a refused run-up, and after
/// a fall resume on a known leg, walk back to a checkpoint on the same level, or end. Ported from grindless
/// autosightseeinglog's jump controller (with its author's written permission), reworked from its async loops into a state
/// machine driven by the frames. Every wait has a bound: <see cref="MostMisses"/> per climb, <see cref="MostMissesOnALeg"/> on
/// one leg, <see cref="MostWalksBack"/> per recovery, <see cref="LegLimit"/> per walk, <see cref="SettleLimit"/> to settle,
/// <see cref="BuffLimit"/> for Sprint or Peloton to wear off, <see cref="Limit"/> for the whole climb, and one return to the
/// entrance by ordinary travel.
/// </summary>
internal sealed class JumpClimb
{
    public const int MostMisses = 8, MostMissesOnALeg = 3, MostWalksBack = 3, MostDismounts = 4;
    public const double LegLimit = 20, SettleLimit = 8, BuffLimit = 35, RecoveryLimit = 25, IntoLimit = 20, StallLimit = 2, DismountAgain = 1.5;
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

    /// <summary>The volume is walked into straight from the top (as grindless does) when it is no more than this far above or below; farther, the climb ends <see cref="JumpEnd.IntoFailed"/>.</summary>
    public const float IntoRise = 6f;

    /// <summary>At the top means standing within this of the route's last point (and 1.5 up or down).</summary>
    public const float TopReach = 2f;

    /// <summary>A step starts only facing within this of its way (radians, about 10 degrees); at most <see cref="MostTurns"/> frames of turning.</summary>
    public const float FacingSlack = 0.17f;
    public const int MostTurns = 3;

    private const float WalkWithin = 0.75f, RetraceArrive = 0.1f;

    private enum Phase { Settle, Dismount, BuffWait, Facing, Walk, RunUp, Pressing, Flight, Done }

    private readonly JumpRoute route;
    private readonly IJumpGround ground;
    private readonly Vector3 stand;
    private readonly int[] missesByLeg;
    private readonly Queue<string> lines = new();

    private Phase phase;
    private double startedAt, since;
    private int leg, runStart, correctionLeg, misses, dismounts;
    private bool skipStartWalk, warnedSlow, slowToTell, reTravelled, onFoot;
    private double dismountAt;

    // Turning to face the next step.
    private Vector3 faceTo;
    private int turns;
    private Func<JumpSeen, JumpOrder>? faced;

    // Settling.
    private JumpGrounding grounding = new();
    private Func<JumpSeen, bool, JumpOrder>? settled;

    // Walking.
    private Vector3 walkTo;
    private float walkArrive, walkLanding, walkNearest;
    private bool walkAlways, walkInto, walkLost;
    private double walkLimit;
    private JumpCorrectionGuard? walkGuard;
    private JumpRecoveryPath? walkPath;
    private int walkPathIndex;
    private Vector3 stallFrom;
    private double stallSince;
    private string walkWhat = "";
    private Func<JumpSeen, bool, JumpOrder>? walkedThen;
    // Whether the character came to rest after the last walk (a walk's caller sees only whether it reached its point).
    private bool walkSettled;

    // Jumping.
    private JumpStep step;
    private JumpStep? nextStep;
    private JumpRunUp? runUp;
    private JumpVelocity? velocity;
    private JumpSample from, launch, previous;
    private double previousElapsed, maxFrame;
    private float runUpMeters, speed;
    private float? room, launchRange;
    private bool predicts;
    private JumpFlight? flight;
    private FlightDecision flightResult;
    /// <summary>Metres from the landing point within which an airborne jump gives no input (<see cref="NearOrPast"/>).</summary>
    public const float NearPointMeters = 0.35f;
    // A jump still on the ground a fifth of a second after the press is never steered again (as grindless does).
    private bool flightLetGo;
    private readonly List<JumpSample> airborne = new();

    public JumpClimb(JumpRoute route, IJumpGround ground, Vector3 stand)
    {
        this.route = route;
        this.ground = ground;
        this.stand = stand;
        missesByLeg = new int[route.Length];
        phase = Phase.Done;
    }

    public JumpTrajectory Trajectory { get; } = new();
    public JumpFrameRate FrameRate { get; } = new();
    public JumpEnd End { get; private set; }
    public bool Finished => End != JumpEnd.None;
    public int Leg => leg;
    public int Misses => misses;
    /// <summary>The leg that ended the climb (for its message).</summary>
    public int FailedLeg { get; private set; } = -1;
    public JumpRoute Route => route;

    /// <summary>Debug-log lines (English, no names), oldest first.</summary>
    public string? TakeLine() => lines.Count > 0 ? lines.Dequeue() : null;

    /// <summary>True once, the first time the run-ups average below 40 fps.</summary>
    public bool TakeSlowWarning()
    {
        var tell = slowToTell;
        slowToTell = false;
        return tell;
    }

    /// <summary>The leg already stood on (verified floor) to climb from, or -1: never an unvisited leg by mere nearness.</summary>
    public static int StandingLeg(JumpRoute route, IJumpGround ground, Vector3 position, bool airborne, int lastAllowedLeg = int.MaxValue)
    {
        var nearest = JumpPosition.NearestLeg(route, position, airborne, lastAllowedLeg);
        return nearest >= 0 && JumpLanding.CanCorrect(position, route[nearest].Point, route.Recorded, ground.InspectWalk(position, route[nearest].Point))
            ? nearest : -1;
    }

    /// <summary>
    /// Up on the route's roofs: above the street at its foot, and close to one of its steps across (<see cref="RoofReach"/>) and in
    /// height (<see cref="RoofRise"/>). A raised street, a slope or a balcony near the entrance that no step stands on is not: from
    /// there the trip travels as usual.
    /// </summary>
    public static bool OnRoof(JumpRoute route, Vector3 position)
    {
        if (position.Y <= route.Entrance.Y + 2f) return false;
        for (var leg = 1; leg < route.Length; leg++)
            if (JumpPosition.OnPoint(position, route[leg].Point, RoofReach, RoofRise)) return true;
        return false;
    }

    /// <summary>How near a step, across and in height, a raised character counts as on the route's roofs (<see cref="OnRoof"/>).</summary>
    public const float RoofReach = 6f, RoofRise = 1.5f;

    public void Start(int startLeg, double now)
    {
        startedAt = now;
        End = JumpEnd.None;
        Note($"climbing from leg {startLeg + 1}/{route.Length} ({(route.Recorded ? "recorded" : "scripted")} route)");
        Resume(startLeg);
    }

    /// <summary>
    /// A start on a roof by the route but on none of its legs (<see cref="OnRoof"/>): never ground travel from there (as grindless).
    /// The climb walks back onto the route the way it does after a fall (an earlier leg on this level, then a checked roof walk);
    /// with no way back it ends <see cref="JumpEnd.Stranded"/> (or <see cref="JumpEnd.NeedsEntrance"/> at street level). No miss is counted.
    /// </summary>
    public void StartFromRoof(double now)
    {
        startedAt = now;
        End = JumpEnd.None;
        Note($"climbing from a roof by the route ({(route.Recorded ? "recorded" : "scripted")} route)");
        phase = Phase.Settle;
        grounding = new JumpGrounding();
        since = double.NaN;
        settled = (t, ok) => Recover(t, ok, route.Length - 1);
    }

    /// <summary>
    /// After the one return by ordinary travel: climb again from <paramref name="startLeg"/> (the entrance, or a leg the character
    /// was found standing on), with the misses and what was learned kept. The climb's clock starts again at <paramref name="now"/>:
    /// the travel back doesn't count towards <see cref="Limit"/>.
    /// </summary>
    public void ResumeAfterTravel(int startLeg, double now)
    {
        reTravelled = true;
        onFoot = false;
        startedAt = now;
        End = JumpEnd.None;
        Resume(startLeg);
    }

    public JumpOrder Next(JumpSeen s)
    {
        if (Finished) return JumpOrder.Hold;
        if (s.Seconds - startedAt > Limit.TotalSeconds) return Finish(JumpEnd.TookTooLong, "the climb took too long");
        // A mount is got off once at the start; one the player gets on later is theirs, never fought.
        if (!s.Mounted) onFoot = true;
        else if (onFoot) return Finish(JumpEnd.Mounted, "the character got on a mount");
        switch (phase)
        {
            case Phase.Settle:
                if (double.IsNaN(since)) since = s.Seconds;
                if (grounding.Check(s.Sample)) return settled!(s, true);
                return s.Seconds - since >= SettleLimit ? settled!(s, false) : JumpOrder.Hold;
            case Phase.Dismount:
                if (!s.Mounted) return Settle(s, StartStep);
                if (s.Seconds < dismountAt) return JumpOrder.Hold;
                if (dismounts >= MostDismounts) return Finish(JumpEnd.CantDismount, "couldn't get off the mount");
                dismounts++;
                dismountAt = s.Seconds + DismountAgain;
                return new JumpOrder(JumpMove.None, Dismount: true);
            case Phase.BuffWait:
                if (!s.SpeedBuff) return Settle(s, (t, ok) => ok ? StartJump(t) : LegDone(t, false));
                return s.Seconds - since >= BuffLimit ? LegDone(s, false) : JumpOrder.Hold;
            case Phase.Facing:
                return FacingFrame(s);
            case Phase.Walk:
                return WalkFrame(s);
            case Phase.RunUp:
                return RunUpFrame(s);
            case Phase.Pressing:
                // The game refused the press (or the run never said it took it): a miss, as grindless counts it.
                return LegDone(s, false);
            case Phase.Flight:
                return FlightFrame(s);
            default:
                return JumpOrder.Hold;
        }
    }

    /// <summary>The run's answer to <see cref="JumpOrder.PressJump"/> this frame: whether the game took the press.</summary>
    public void Pressed(bool taken)
    {
        if (phase != Phase.Pressing) return;
        if (taken)
        {
            phase = Phase.Flight;
            return;
        }
        Note($"leg {leg + 1}: the game refused the jump");
    }

    // ---- Legs ----------------------------------------------------------------------------------------------------------

    private void Resume(int startLeg)
    {
        runStart = startLeg;
        correctionLeg = startLeg;
        skipStartWalk = false;
        leg = startLeg;
        BeginLeg();
    }

    private void BeginLeg()
    {
        if (leg == runStart && skipStartWalk)
        {
            skipStartWalk = false;
            leg++;
        }
        if (leg >= route.Length)
        {
            Note($"at the top of the jump route after {misses} miss(es)");
            BeginInto();
            return;
        }
        step = leg == runStart ? JumpStep.Walk(route[leg].Point) with { LandingTolerance = route[leg].LandingTolerance } : route[leg];
        nextStep = leg + 1 < route.Length ? route[leg + 1] : null;
        phase = Phase.Settle;
        grounding = new JumpGrounding();
        since = double.NaN;
        settled = StartStep;
    }

    private JumpOrder StartStep(JumpSeen s, bool grounded)
    {
        if (!grounded) return LegDone(s, false);
        if (s.Mounted)
        {
            phase = Phase.Dismount;
            return JumpOrder.Hold;
        }
        if (!step.Jumps && !step.Drops)
        {
            var correction = leg == correctionLeg && leg > 0;
            var tolerance = step.LandingTolerance;
            var arrive = tolerance < JumpPosition.AlignMeters ? MathF.Min(route.ArriveMeters, tolerance * 0.75f) : route.ArriveMeters;
            return Walk(s, $"leg {leg + 1} walk", step.Point, arrive, route.Recorded ? tolerance : 0.5f, correction,
                correction ? new JumpCorrectionGuard(s.Position, step.Point) : null, null, LegLimit, LegDone);
        }
        if (s.SpeedBuff)
        {
            Note($"leg {leg + 1}: waiting for Sprint or Peloton to wear off before measuring the run-up");
            phase = Phase.BuffWait;
            since = s.Seconds;
            return JumpOrder.Hold;
        }
        return StartJump(s);
    }

    private JumpOrder StartJump(JumpSeen s) => s.Airborne ? LegDone(s, false) : FaceFirst(s, step.Point, StartJumpFacing);

    private JumpOrder StartJumpFacing(JumpSeen s)
    {
        if (s.Airborne) return LegDone(s, false);
        from = launch = previous = s.Sample;
        speed = 0;
        maxFrame = 0;
        launchRange = null;
        airborne.Clear();
        runUpMeters = JumpPhysics.LaunchDistance(step.RunUpSeconds);
        // An unrecorded route's point only marks its ledge and takes any landing within a metre: aiming the predicted arc at
        // it would refuse jumps that land.
        predicts = route.Recorded && !step.PreserveRunUp;
        if (step.Jumps && step.RunUpSeconds > 0f)
        {
            room = ground.RunUpRoom(s.Position, step.Point, JumpRunUp.RoomScanMeters(runUpMeters), step.RunUpSlope);
            runUp = new JumpRunUp(s.Position, step.Point, runUpMeters, s.Seconds, step.RunUpSlope);
            velocity = new JumpVelocity(from);
            previousElapsed = double.MaxValue;
            phase = Phase.RunUp;
            return Toward(s, step.Point, JumpMove.Run);
        }
        runUp = null;
        if (step.Drops)
        {
            Note($"leg {leg + 1}: walking off the ledge to {Spot(step.Point)} without pressing Jump");
            return BeginFlight(s, Toward(s, step.Point, JumpMove.Run));
        }
        // A standing jump: pressed with no input, then steered in the air.
        flightLetGo = false;
        phase = Phase.Pressing;
        flight = new JumpFlight(launch.Position, step.Point, launch.Seconds, step.RunUpSlope < 0f);
        return new JumpOrder(JumpMove.None, PressJump: true);
    }

    private JumpOrder RunUpFrame(JumpSeen s)
    {
        var now = s.Sample;
        var elapsed = now.Seconds - previous.Seconds;
        if (elapsed <= 0) return Toward(s, step.Point, JumpMove.Run);
        launch = now;
        maxFrame = Math.Max(maxFrame, elapsed);
        FrameRate.Add(elapsed);
        velocity!.Add(now);
        speed = velocity.Speed;
        var nextTravel = (speed + velocity.NextSpeed) * 0.5f * (float)elapsed;
        // The shorter of the last two frames, so one hitch can't widen the slack.
        var frameTravel = speed * (float)Math.Min(elapsed, previousElapsed);
        previousElapsed = elapsed;
        var travelled = JumpPosition.Across(from.Position, now.Position);
        float? range = null, nextRange = null;
        var rise = step.Point.Y - now.Position.Y;
        if (predicts && Trajectory.TryRange(travelled, rise, out var predicted))
        {
            range = predicted;
            if (Trajectory.TryRange(travelled + nextTravel, rise, out var next)) nextRange = next + nextTravel;
        }
        else if (predicts && !Trajectory.CanReachHeight(rise))
        {
            Note($"leg {leg + 1}: the landing is above the measured jump's apex; no launch window");
            return Retrace(s);
        }
        var decision = runUp!.Check(now, range, nextRange, room, nextTravel, frameTravel);
        if (decision == RunUpDecision.Jump)
        {
            launchRange = range;
            flightLetGo = false;
            phase = Phase.Pressing;
            flight = new JumpFlight(launch.Position, step.Point, launch.Seconds, step.RunUpSlope < 0f);
            return Toward(s, step.Point, JumpMove.Run) with { PressJump = true };
        }
        if (decision != RunUpDecision.Continue)
        {
            Note($"leg {leg + 1}: run-up refused ({decision}), wanted {runUpMeters:0.000}, moved {travelled:0.000}, speed {speed:0.00}/s, "
                + $"floor ahead {(room is { } r ? $"{r:0.00}" : "unseen")}, frame {elapsed * 1000:0} ms (max {maxFrame * 1000:0}), {Trajectory.Count} arc(s) learned");
            return decision == RunUpDecision.Fell ? LegDone(s, false) : Retrace(s);
        }
        previous = now;
        return Toward(s, step.Point, JumpMove.Run);
    }

    private JumpOrder BeginFlight(JumpSeen s, JumpOrder order)
    {
        flightLetGo = false;
        flight = new JumpFlight(launch.Position, step.Point, launch.Seconds, step.RunUpSlope < 0f);
        phase = Phase.Flight;
        return order;
    }

    private JumpOrder FlightFrame(JumpSeen s)
    {
        var sample = s.Sample;
        maxFrame = Math.Max(maxFrame, sample.Seconds - previous.Seconds);
        previous = sample;
        flightResult = flight!.Check(sample);
        if (sample.Airborne) airborne.Add(sample);
        if (flightResult is FlightDecision.WaitingForTakeoff or FlightDecision.Flying)
        {
            // A jump that hasn't left the ground after a fifth of a second isn't pushed on towards the edge, not even once it
            // takes off late: the run-up it was timed on is gone.
            if (!step.Drops && flightResult == FlightDecision.WaitingForTakeoff && sample.Seconds - launch.Seconds > 0.2) flightLetGo = true;
            return flightLetGo || NearOrPast(s) ? JumpOrder.Hold : Toward(s, step.Point, JumpMove.Run);
        }
        // First contact, also off target: stop before anything can walk off.
        return Settle(s, AfterFlight);
    }

    /// <summary>
    /// Airborne within <see cref="NearPointMeters"/> of the landing point, or past it along the jump: no input. The game keeps a
    /// jump's direction in the air and takes new input only at a contact; the aim at a point just behind the character would turn
    /// a touch of the ledge (a landing at the apex's height) into a jump back off it. A drop's walk off the ledge is not a flight yet.
    /// A hop that starts that near (onto a step beside the takeoff) is steered on until it passes the point: held, it would go
    /// straight up and come back down where it started.
    /// </summary>
    private bool NearOrPast(JumpSeen s)
    {
        if (!s.Airborne || step.Drops) return false;
        if (JumpPosition.Across(s.Position, step.Point) <= NearPointMeters
            && JumpPosition.Across(launch.Position, step.Point) > NearPointMeters) return true;
        var line = new Vector2(step.Point.X - launch.Position.X, step.Point.Z - launch.Position.Z);
        var left = new Vector2(step.Point.X - s.Position.X, step.Point.Z - s.Position.Z);
        return line.LengthSquared() > 0f && Vector2.Dot(line, left) <= 0f;
    }

    private JumpOrder AfterFlight(JumpSeen s, bool grounded)
    {
        var run = JumpPosition.Across(from.Position, launch.Position);
        var arc = default(JumpArc);
        var fitted = step.Jumps && !step.PreserveRunUp && Trajectory.Observe(airborne, launch, run, out arc);
        var landed = flightResult == FlightDecision.Touchdown && grounded && !s.Airborne && JumpPosition.OnPoint(s.Position, step.Point, 1f);
        var fps = FrameRate.AverageSeconds > 0 ? 1 / FrameRate.AverageSeconds : 0;
        Note($"jump leg {leg + 1}/{route.Length}: {flightResult}{(step.Drops ? " (drop)" : "")}; run-up {run:0.000}/{runUpMeters:0.000}, launch speed {speed:0.00}/s, "
            + $"landing {JumpPosition.Across(s.Position, step.Point):0.00} across {s.Position.Y - step.Point.Y:+0.00;-0.00} high, apex {flight!.Apex - launch.Position.Y:0.00}, "
            + $"{fps:0} fps (max frame {maxFrame * 1000:0} ms)"
            + (launchRange is { } p ? $", predicted {p:0.000} for {JumpPosition.Across(launch.Position, step.Point):0.000}" : "")
            + (fitted ? $"; learned arc up {arc.VerticalSpeed:0.00}/s, gravity {arc.Gravity:0.0}, across {arc.HorizontalSpeed:0.00}/s" : ""));
        if (!landed)
        {
            if (step.Jumps && !flight.RoseFromLaunch) Note($"leg {leg + 1}: no rise above 0.10 after the press (startup footing or collision)");
            return LegDone(s, false);
        }
        if (JumpPosition.NeedsLandingAlignment(s.Position, step.Point, route.Recorded, nextStep, step.LandingTolerance))
        {
            var floor = ground.InspectWalk(s.Position, step.Point);
            var tolerance = step.LandingTolerance;
            if (!JumpLanding.CanCorrect(s.Position, step.Point, route.Recorded, floor))
            {
                // Only up to the point: a walk down an unseen roof could go over its edge before the guard notices the drop.
                if (floor == JumpFloorPath.Blocked || !JumpLanding.CloseFoothold(s.Position, step.Point) || s.Position.Y > step.Point.Y)
                {
                    Note($"leg {leg + 1}: landing correction blocked ({floor})");
                    return LegDone(s, false);
                }
                // Touched down just off the point where the rays see no floor (a hop onto a sloping roof): the next standing hop
                // is timed from the point, so walk the rest, guarded against a fall; if that fails, stand where it landed.
                Note($"leg {leg + 1}: no floor seen under the landing ({floor}); walking the {JumpPosition.Across(s.Position, step.Point):0.00} to the point");
                var point = step.Point;
                return Walk(s, $"leg {leg + 1} align", point, MathF.Min(route.ArriveMeters, tolerance * 0.75f), tolerance, true,
                    new JumpCorrectionGuard(s.Position, point), null, LegLimit, (t, ok) =>
                    {
                        if (ok) return LegDone(t, true);
                        var keep = walkSettled && !walkLost && !t.Airborne && JumpLanding.CloseFoothold(t.Position, point);
                        Note($"leg {leg + 1}: {(keep ? "keeping the foothold" : "lost the foothold")}");
                        return LegDone(t, keep);
                    });
            }
            return Walk(s, $"leg {leg + 1} align", step.Point, MathF.Min(route.ArriveMeters, tolerance * 0.75f), tolerance, true,
                new JumpCorrectionGuard(s.Position, step.Point), null, LegLimit, LegDone);
        }
        return LegDone(s, true);
    }

    /// <summary>A refused run-up never left the ground and ran a straight line: walk it back and try the jump again.</summary>
    private JumpOrder Retrace(JumpSeen s)
    {
        var line = runUp!;
        return Settle(s, (t, ok) =>
        {
            if (!ok || !line.Supports(t.Sample)) return LegDone(t, false);
            Note($"leg {leg + 1}: walking {JumpPosition.Across(t.Position, line.From):0.00} back along the run-up to try again");
            return Walk(t, $"leg {leg + 1} retrace", line.From, RetraceArrive * 0.75f, RetraceArrive, true,
                new JumpCorrectionGuard(t.Position, line.From), null, LegLimit, (u, back) => back ? Stopped(u, true) : LegDone(u, false));
        });
    }

    private JumpOrder LegDone(JumpSeen s, bool reached)
    {
        if (reached)
        {
            leg++;
            BeginLeg();
            return JumpOrder.Hold;
        }
        var following = JumpPosition.FollowingWalkLeg(route, leg, s.Position, s.Airborne);
        if (following >= 0 && JumpLanding.CanCorrect(s.Position, route[following].Point, route.Recorded, ground.InspectWalk(s.Position, route[following].Point)))
        {
            Note($"leg {leg + 1}: settled on the following walk point {following + 1}; going on from there");
            correctionLeg = following;
            leg = following;
            BeginLeg();
            return JumpOrder.Hold;
        }
        return Stopped(s, false);
    }

    /// <summary>A leg missed (or a refused run-up walked back): count it and find the way on.</summary>
    private JumpOrder Stopped(JumpSeen s, bool steppedBack)
    {
        var missed = Math.Min(leg, route.Length - 1);
        if (FrameRate.IsSlow && !warnedSlow)
        {
            warnedSlow = slowToTell = true;
            Note($"run-ups average {FrameRate.AverageSeconds * 1000:0} ms a frame (about {1 / FrameRate.AverageSeconds:0} fps)");
        }
        var onLeg = ++missesByLeg[missed];
        misses++;
        Note($"leg {missed + 1}/{route.Length} missed ({onLeg} on this leg, {misses} in all){(steppedBack ? "; back at the run-up's start" : "")}");
        if (onLeg >= MostMissesOnALeg)
        {
            FailedLeg = missed;
            return Finish(JumpEnd.LegFailed, $"missed leg {missed + 1} {onLeg} times");
        }
        if (misses >= MostMisses)
        {
            FailedLeg = missed;
            return Finish(JumpEnd.TooManyMisses, $"gave up after {misses} misses");
        }
        if (steppedBack)
        {
            // Back where the refused run-up began: a recorded takeoff is aligned again as on any resume, an unrecorded one isn't.
            runStart = correctionLeg = Math.Max(0, missed - 1);
            leg = runStart;
            skipStartWalk = !route.Recorded;
            BeginLeg();
            return JumpOrder.Hold;
        }
        return Settle(s, (t, ok) => Recover(t, ok, missed));
    }

    // ---- Recovery ------------------------------------------------------------------------------------------------------

    private int backLeg, walksBack;

    private JumpOrder Recover(JumpSeen s, bool grounded, int missed)
    {
        if (!grounded) return Finish(JumpEnd.Stranded, "never settled after the miss");
        var stoodOn = StandingLeg(route, ground, s.Position, s.Airborne, missed);
        if (stoodOn >= 0)
        {
            Note($"still on the route at leg {stoodOn + 1}");
            Resume(stoodOn);
            return JumpOrder.Hold;
        }
        backLeg = missed - 1;
        walksBack = 0;
        return WalkBack(s, missed);
    }

    private JumpOrder WalkBack(JumpSeen s, int missed)
    {
        while (backLeg > 0 && walksBack < MostWalksBack)
        {
            var target = backLeg--;
            if (ground.InspectWalk(s.Position, route[target].Point) != JumpFloorPath.Supported) continue;
            walksBack++;
            Note($"fell to {Spot(s.Position)}; walking to leg {target + 1} on this level");
            return Walk(s, $"back to leg {target + 1}", route[target].Point, route.ArriveMeters, route.Recorded ? JumpPosition.AlignMeters : 0.5f,
                false, null, null, LegLimit, (t, ok) =>
                {
                    if (!ok) return WalkBack(t, missed);
                    Resume(target);
                    return JumpOrder.Hold;
                });
        }
        foreach (var checkpoint in JumpRecoveryPath.Checkpoints(route, missed - 1))
        {
            if (!JumpRecoveryPath.TryCreate(s.Position, route[checkpoint].Point, ground.FloorNear, ground.Clear, out var path, out var failure) || path == null)
            {
                if (failure != JumpRecoveryFailure.TooFar) Note($"no supported roof walk to leg {checkpoint + 1} ({failure})");
                continue;
            }
            Note($"walking back over the roof to leg {checkpoint + 1} over {path.Points.Count} checked floor points");
            // Once moving, never try another path from the now stale start.
            return Walk(s, $"roof back to leg {checkpoint + 1}", route[checkpoint].Point, RetraceArrive, JumpPosition.AlignMeters, true, null, path,
                RecoveryLimit, (t, ok) =>
                {
                    if (!ok) return Strand(t, "the roof walk stopped before the takeoff");
                    Resume(checkpoint);
                    return JumpOrder.Hold;
                });
        }
        return Strand(s, $"no way back onto the route from {Spot(s.Position)}");
    }

    /// <summary>No way back from here: at street level the run takes the character to the entrance (once); anywhere else the climb ends.</summary>
    private JumpOrder Strand(JumpSeen s, string why)
        => JumpLanding.IsAtRouteGroundLevel(s.Position, route.Entrance) && !reTravelled
            ? Finish(JumpEnd.NeedsEntrance, $"{why}; back at street level, returning to the entrance")
            : Finish(JumpEnd.Stranded, why);

    // ---- The last steps into the volume --------------------------------------------------------------------------------

    private void BeginInto()
    {
        phase = Phase.Settle;
        grounding = new JumpGrounding();
        since = double.NaN;
        settled = (s, grounded) =>
        {
            if (s.Inside) return Finish(JumpEnd.Top, "in the vista's spot");
            if (!grounded || !JumpPosition.OnPoint(s.Position, route.Top, TopReach, 1.5f))
                return Finish(JumpEnd.IntoFailed, $"not at the route's top ({Spot(s.Position)})");
            // Too far above or below for a straight walk: never handed to ground travel from a roof.
            if (MathF.Abs(s.Position.Y - stand.Y) > IntoRise) return Finish(JumpEnd.IntoFailed, $"the spot is {s.Position.Y - stand.Y:+0.0;-0.0} from the top");
            walkInto = true;
            return Walk(s, "into the vista", stand, 0.1f, float.MaxValue, false, null, null, IntoLimit,
                (t, reached) => reached ? Finish(JumpEnd.Top, "in the vista's spot") : Finish(JumpEnd.IntoFailed, "the walk into the vista's spot failed"));
        };
    }

    // ---- Walking -------------------------------------------------------------------------------------------------------

    private JumpOrder Walk(JumpSeen s, string what, Vector3 to, float arrive, float landing, bool always, JumpCorrectionGuard? guard,
        JumpRecoveryPath? path, double limit, Func<JumpSeen, bool, JumpOrder> then)
    {
        phase = Phase.Walk;
        walkWhat = what;
        walkTo = to;
        walkArrive = arrive;
        walkLanding = landing;
        walkAlways = always;
        walkGuard = guard;
        walkPath = path;
        walkPathIndex = 1;
        walkLimit = limit;
        walkLost = false;
        walkNearest = float.MaxValue;
        since = stallSince = s.Seconds;
        stallFrom = s.Position;
        walkedThen = then;
        var first = path != null ? path.Points[Math.Min(1, path.Points.Count - 1)] : to;
        return FaceFirst(s, first, t =>
        {
            // The walk's clocks start once the character faces its way.
            phase = Phase.Walk;
            since = stallSince = t.Seconds;
            stallFrom = t.Position;
            return WalkFrame(t);
        });
    }

    /// <summary>Turns the character to face <paramref name="point"/> first when it faces away (a few frames at most), then goes on.</summary>
    private JumpOrder FaceFirst(JumpSeen s, Vector3 point, Func<JumpSeen, JumpOrder> then)
    {
        faceTo = point;
        turns = 0;
        faced = then;
        phase = Phase.Facing;
        return FacingFrame(s);
    }

    private JumpOrder FacingFrame(JumpSeen s)
    {
        var wanted = Heading.Of(faceTo - s.Position);
        if (JumpPosition.Across(s.Position, faceTo) < 0.05f || MathF.Abs(Heading.Wrap(wanted - s.Facing)) <= FacingSlack || turns >= MostTurns)
            return faced!(s);
        turns++;
        return new JumpOrder(JumpMove.None, wanted, Face: true);
    }

    private JumpOrder WalkFrame(JumpSeen s)
    {
        var p = s.Position;
        if (walkInto && s.Inside) return EndWalk(s, true);
        walkLost = walkGuard?.LostFooting(s.Sample) == true || walkPath != null && (s.Airborne || !walkPath.Contains(p));
        if (walkLost || s.Airborne && p.Y - walkTo.Y < -0.6f) return EndWalk(s, true);
        var target = walkTo;
        if (walkPath != null)
        {
            while (walkPathIndex < walkPath.Points.Count - 1 && JumpPosition.Across(p, walkPath.Points[walkPathIndex]) <= 0.15f) walkPathIndex++;
            target = walkPath.Points[Math.Min(walkPathIndex, walkPath.Points.Count - 1)];
        }
        var left = JumpPosition.Across(p, walkTo);
        if (left <= walkArrive) return EndWalk(s, true);
        // Past the point and moving away: stop rather than circle round it.
        if (left < 0.3f && left > walkNearest + 0.05f) return EndWalk(s, true);
        walkNearest = MathF.Min(walkNearest, left);
        if (Vector3.Distance(p, stallFrom) > 0.1f)
        {
            stallFrom = p;
            stallSince = s.Seconds;
        }
        else if (s.Seconds - stallSince >= StallLimit) return EndWalk(s, true);
        if (s.Seconds - since >= walkLimit) return EndWalk(s, false);
        // Narrow takeoffs are approached at walking pace, so one frame can't carry the character across them.
        return Toward(s, target, walkAlways || left < WalkWithin ? JumpMove.Walk : JumpMove.Run);
    }

    private JumpOrder EndWalk(JumpSeen s, bool completed)
    {
        var lost = walkLost;
        var into = walkInto;
        walkInto = false;
        var then = walkedThen!;
        return Settle(s, (t, grounded) =>
        {
            walkSettled = grounded;
            var reached = completed && grounded && !lost && !t.Airborne && (into ? t.Inside : JumpPosition.OnPoint(t.Position, walkTo, walkLanding));
            Note($"{walkWhat}: {(reached ? "reached" : "MISSED")}, {JumpPosition.Across(t.Position, walkTo):0.00} across {t.Position.Y - walkTo.Y:+0.00;-0.00} high"
                + (lost ? "; stopped on losing the footing" : completed ? "" : "; ran out of time"));
            return then(t, reached);
        });
    }

    // ---- Small pieces --------------------------------------------------------------------------------------------------

    private JumpOrder Settle(JumpSeen s, Func<JumpSeen, bool, JumpOrder> then)
    {
        phase = Phase.Settle;
        grounding = new JumpGrounding();
        grounding.Check(s.Sample);
        since = s.Seconds;
        settled = then;
        return JumpOrder.Hold;
    }

    private static JumpOrder Toward(JumpSeen s, Vector3 point, JumpMove pace) => new(pace, Heading.Of(point - s.Position));

    private JumpOrder Finish(JumpEnd end, string why)
    {
        End = end;
        phase = Phase.Done;
        Note($"climb ended ({end}): {why}");
        return JumpOrder.Hold;
    }

    private void Note(string text) => lines.Enqueue(text);

    private static string Spot(Vector3 p) => FormattableString.Invariant($"({p.X:0.00} {p.Y:0.00} {p.Z:0.00})");
}
