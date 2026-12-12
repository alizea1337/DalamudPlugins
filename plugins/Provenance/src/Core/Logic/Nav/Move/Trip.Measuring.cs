using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The movement values a trip measures for itself (<see cref="MoveMeasures"/>), at the state changes it already has:
/// mounting from the press to mounted, a take-off from the first jump to flying (with the distance it covered), the climb
/// right after it, a landing from the press to down, a link from handing it over to its far end, a plot's gate from
/// arriving at it to open, a jump or a drop in the air. A step gives a sample only when it finished normally: at the
/// first try, not held by a talk or a wait on the way (the mount's own cast excepted), not failed or cut short.
/// </summary>
public sealed partial class Trip
{
    /// <summary>A take-off starts moving when the character crossed the ground at least this fast on the frame of the jump.</summary>
    private const float MovingFrom = 1f;
    private readonly List<MeasureSample> samples = new();
    /// <summary>When the step under way started being timed (NaN: it isn't), and whether a hold came in since.</summary>
    private double stepFrom = double.NaN;
    private bool stepHeld;
    private Vector3 takeOffFrom;
    private bool takeOffMoving;
    private bool? takeOffManual;
    /// <summary>
    /// The take-off under way goes as planned: its first jump was taken (not refused), and a forward take-off flew before running out of
    /// its ramp. Only such a take-off gives its time, distance and climb.
    /// </summary>
    private bool takeOffPlanned;
    private double gateWait = double.NaN;
    private ClimbWatch? climb;
    /// <summary>How fast the character crossed the ground between the last two frames, in yalms a second.</summary>
    private float groundSpeed;

    /// <summary>The samples this trip took so far (a copy), for <see cref="MoveMeasures.Record"/> at its end.</summary>
    public IReadOnlyList<MeasureSample> Samples => samples.ToArray();

    private readonly SpeedWatch speedWatch = new();
    private readonly List<SpeedSample> speedSamples = new();

    /// <summary>The steady stretches ridden or flown so far (a copy), for the speed book at the trip's end (<see cref="SpeedBook.Record"/>).</summary>
    public IReadOnlyList<SpeedSample> SpeedSamples => speedSamples.ToArray();

    /// <summary>
    /// The frame for the speed book (<see cref="SpeedWatch"/>): riding on along a walk (on the mount, not turning a ridden corner or
    /// standing to turn one) or flying on along a cruise, in neither case held, swimming, diving or with Sprint's status on (that speed
    /// may not be the mount's own), and still in the phase the frame began in. A ride with Jog's status on is sampled as its own kind
    /// (<see cref="SpeedKind.RideJogging"/>: whether Jog lasts onto the mount and speeds it isn't known). Any other frame ends the stretch
    /// under way, a change of Jog's status too.
    /// </summary>
    private void WatchSpeed(TripSense s, TripOrder order, TripPhase began)
    {
        SpeedKind? kind = null;
        if (order.Move && Phase == began && !s.Occupied && !s.Diving && !s.Swimming && !s.Sprinting)
        {
            if (Phase == TripPhase.Walk && s.Mounted && !s.Flying && curve == null && !turningStanding) kind = s.Jogging ? SpeedKind.RideJogging : SpeedKind.Ride;
            else if (Phase == TripPhase.Walk && s.Jogging && !s.Mounted && !s.Flying && curve == null && !turningStanding) kind = SpeedKind.Jog;
            else if (Phase == TripPhase.Cruise && s.Flying) kind = SpeedKind.Fly;
        }
        if (speedWatch.Frame(s.Time, s.Position, kind) is { } sample) speedSamples.Add(sample);
    }

    /// <summary>A held frame or the trip stopped from outside: the stretch under way ends (kept when it was long enough).</summary>
    private void EndSpeedStretch()
    {
        if (!double.IsNaN(lastSeen) && speedWatch.Frame(lastSeen, previous, null) is { } sample) speedSamples.Add(sample);
    }

    /// <summary>
    /// Frames further apart than this mean the game stalled (a hitch, a model loading): a step timed across one says how long
    /// the stall took, not the step, so it gives no sample. A link is the exception: its loading screen may stall the frames,
    /// and that is part of what taking it costs.
    /// </summary>
    internal const double FrameGap = 0.25;

    private void WatchFrameGap(double now)
    {
        if (!double.IsNaN(lastSeen) && now - lastSeen > FrameGap && Phase != TripPhase.Link) stepHeld = true;
    }

    private void StartStep(double now)
    {
        stepFrom = now;
        stepHeld = false;
    }

    private void StopStep()
    {
        stepFrom = double.NaN;
        stepHeld = false;
        gateWait = double.NaN;
    }

    /// <summary>The step under way ended normally after one try: its time since it started, or null when it can't count.</summary>
    private double? StepTime(double now, bool firstTry = true)
    {
        if (double.IsNaN(stepFrom) || stepHeld || !firstTry || now < stepFrom) return null;
        return now - stepFrom;
    }

    private void Sample(MoveMeasure what, double value) => samples.Add(new MeasureSample(what, (float)value));

    private void MountPressed(double now)
    {
        if (tries == 1) StartStep(now);
    }

    private void Mounted(double now)
    {
        if (StepTime(now, tries == 1) is { } seconds) Sample(MoveMeasure.Mount, seconds);
    }

    /// <summary>
    /// The first jump of a take-off: timed from here. It moves when it is a forward take-off (it moves on from the jump, from standing
    /// or after a ground run: <see cref="ForwardTakeOff"/>) or the character was crossing the ground at the jump anyway.
    /// </summary>
    private void TakeOffPressed(TripSense s)
    {
        if (tries != 1) return;
        StartStep(s.Time);
        takeOffFrom = s.Position;
        takeOffMoving = legs[leg].Ramp != null || groundSpeed >= MovingFrom;
        takeOffManual = s.ManualTakeOff;
        takeOffPlanned = true;
    }

    /// <summary>
    /// Flying after the first jump: the take-off's time and distance under the game's take-off mode (none when the mode
    /// couldn't be read: the sample would be filed under a guess), and the climb is watched from here. Only a take-off that
    /// went as planned gives them (<see cref="takeOffPlanned"/>). A flight that starts in the air took no take-off and has neither.
    /// </summary>
    private void TookOff(TripSense s)
    {
        if (StepTime(s.Time, tries == 1) is { } seconds && takeOffManual is { } manual && takeOffPlanned)
        {
            Sample(MoveMeasures.TakeOffTime(takeOffMoving, manual), seconds);
            Sample(MoveMeasures.TakeOffDistance(takeOffMoving, manual), Across(s.Position, takeOffFrom));
        }
        climb = tries > 0 && takeOffPlanned ? new ClimbWatch(s.Time) : null;
        takeOffPlanned = false;
    }

    private void Climbing(TripSense s, TripOrder order)
    {
        if (climb == null) return;
        if (climb.Frame(s.Time, s.Position, order) is { } degrees) Sample(MoveMeasure.Climb, degrees);
        if (climb.Over) climb = null;
    }

    private void LandPressed(double now)
    {
        if (tries == 1) StartStep(now);
    }

    private void Landed(double now)
    {
        if (StepTime(now, tries == 1) is { } seconds) Sample(MoveMeasure.Land, seconds);
    }

    private void LinkHandedOver(double now)
    {
        if (double.IsNaN(stepFrom)) StartStep(now);
    }

    private void LinkArrived(double now)
    {
        if (legs[leg].Link is { } link && MoveMeasures.Link(LinkTable.GroundKind(link.Kind)) is { } what && StepTime(now) is { } seconds)
            Sample(what, seconds);
    }

    private void GateOpen(double now)
    {
        if (double.IsNaN(gateWait) && StepTime(now) is { } waited) gateWait = waited;
    }

    private void ThroughGate()
    {
        if (!double.IsNaN(gateWait) && !stepHeld) Sample(MoveMeasure.Gate, gateWait);
    }

    private void LeftLedge(double now) => StartStep(now);

    private void DownFromLedge(GroundLink link, double now)
    {
        if (link.Kind is LinkKind.Jump or LinkKind.Drop && StepTime(now) is { } seconds)
            Sample(link.Kind == LinkKind.Jump ? MoveMeasure.Jump : MoveMeasure.Drop, seconds);
    }

    /// <summary>
    /// The climb right after take-off, while the mount is told to move forward and climb: how steeply it really climbed
    /// over its first few yalms across. It is a sample of the mount's own limit only when the mount climbed clearly less
    /// steeply than it was told (a mount that does what it is told says nothing about how steeply it can climb).
    /// </summary>
    internal sealed class ClimbWatch(double since)
    {
        /// <summary>Watched this long after flying starts; a sample once the climb has come this far across.</summary>
        private const double Longest = 2.5;
        private const float Across = 3f;
        private const float Least = 5f * MathF.PI / 180, Most = 85f * MathF.PI / 180, Margin = 3f * MathF.PI / 180;
        private Vector3? from;
        private float told, lastPitch;
        private int frames;

        public bool Over { get; private set; }

        /// <summary>One frame: where the mount is, and what it is told now. The climb's angle in degrees once it is measured.</summary>
        public float? Frame(double now, Vector3 at, TripOrder order)
        {
            if (Over) return null;
            if (now - since > Longest) return Stop();
            var climbing = order.Move && order.Pitch > Least && order.Pitch < Most;
            if (from is not { } start)
            {
                if (climbing) (from, lastPitch) = (at, order.Pitch);
                return null;
            }
            // The way from the start to here was flown on the pitches told up to the last frame.
            told += lastPitch;
            frames++;
            lastPitch = order.Pitch;
            var d = at - start;
            var across = new Vector2(d.X, d.Z).Length();
            if (across >= Across)
            {
                Over = true;
                var angle = MathF.Atan2(d.Y, across);
                return angle < told / frames - Margin ? angle * 180 / MathF.PI : null;
            }
            return climbing ? null : Stop();
        }

        private float? Stop()
        {
            Over = true;
            return null;
        }
    }
}
