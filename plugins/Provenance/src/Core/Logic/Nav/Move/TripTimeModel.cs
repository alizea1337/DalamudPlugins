using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// How long the parts of a trip take: the speeds and the fixed times a plan's estimate is made from. Each value starts
/// as the one below (sources: the route-choice research of December 2026, mostly the owner's own debug logs of
/// Provenance 0.33 and 0.34, each named at its value); the values measured on this PC (<see cref="MoveMeasures"/>)
/// replace them by being handed in, so nothing deep in the planner reads a fixed number. Speeds in yalms a second,
/// times in seconds.
/// </summary>
public sealed record TripTimeModel
{
    /// <summary>Running on foot. MoveControl row 1 GroundSpeed 6; the logs: 9 jumps at "run-up 6.0 y/s".</summary>
    public const float StartingRunSpeed = 6f;
    /// <summary>Sprinting on foot (+30 %). The logs: 4 jumps at "run-up 7.8 y/s, sprinting".</summary>
    public const float StartingSprintSpeed = 7.8f;
    /// <summary>
    /// How long Sprint lasts outside a fight, in seconds: the game's own text for the action (Action 3, December 2026: "Duration: 10s
    /// (20s when not in combat)"). The trip never presses it in a fight (<see cref="Trip.SprintFrom"/>).
    /// </summary>
    public const float SprintDuration = 20f;
    /// <summary>
    /// Jogging on foot, the status Jog (Status sheet row 4209). The game's own text (December 2026): Sprint (Action 3) "grants Jog when
    /// the effect expires", and Jog is "Movement speed is increased. Effect ends upon entering battle." and "has no effect in battle";
    /// the status has no timer. How much faster isn't in the game's data: starting value +20 % over <see cref="StartingRunSpeed"/>
    /// (consolegameswiki, the route-choice research; not measured). Jog is taken to last on foot for the rest of a plan once it has
    /// begun, through a ride or a link too, since the text names only a fight as ending it (not checked in game).
    /// </summary>
    public const float StartingJogSpeed = StartingRunSpeed * 1.2f;
    /// <summary>
    /// Riding on the ground with the zone's riding upgrade. The logs: a mounted jump in the Lavender Beds at "run-up
    /// 12.0 y/s" (10.1 yalms in 0.84 s); <see cref="JumpSettings.MountedRunSpeed"/> agrees. 9 without the upgrade (the
    /// MoveControl base); the real speed per character and zone comes from measuring rides.
    /// </summary>
    public const float StartingRideSpeed = 12f;
    /// <summary>Flying. The logs, Lakeland: 570 yalms in 28.7 s; legs of 1,323 to 1,697 yalms at 19.2 to 21.0 y/s.</summary>
    public const float StartingFlySpeed = 20f;
    /// <summary>Mounting up, from the press to mounted. The logs: 1.65, 1.67, 1.68 and 1.71 s.</summary>
    public const float StartingMountSeconds = 1.7f;
    /// <summary>Taking off from standing, from the jump to flying. The logs: 13 take-offs of 0.74 to 0.85 s.</summary>
    public const float StartingTakeOffSeconds = 0.75f;
    /// <summary>Landing, from over the spot to down on the ground. The logs: 0.75, 0.92 and 1.13 s.</summary>
    public const float StartingLandSeconds = 1.0f;
    /// <summary>
    /// A teleport to another zone, from the cast to standing there: 7.2 to 10.4 s over 7 teleports in the logs (the
    /// loading screen depends on the PC). The navigator's own wait for the zone's map comes on top.
    /// </summary>
    public const float StartingTeleportSeconds = 8.5f;
    /// <summary>
    /// A teleport within the zone, from the cast to standing at the other aetheryte: it has a loading screen too, and no log
    /// times one apart, so it starts at the same value until measured.
    /// </summary>
    public const float StartingInZoneTeleportSeconds = StartingTeleportSeconds;
    /// <summary>
    /// A jump across or down a ledge, in the air from the take-off to the landing. Starting value, to be measured: the logs'
    /// mounted jump of 10.1 yalms took 0.84 s. What a jump risks lives in the route's score
    /// (<see cref="RouteRisk.JumpSeconds"/>), not here.
    /// </summary>
    public const float StartingJumpSeconds = 0.9f;
    /// <summary>
    /// A drop off a ledge, in the air from the edge to the ground below. Starting value, to be measured (the drops of 0.65
    /// to 2.42 yalms measured in game fall in well under a second). What it risks lives in <see cref="RouteRisk.DropSeconds"/>.
    /// </summary>
    public const float StartingDropSeconds = 0.5f;
    /// <summary>
    /// A plot's gate, from being at it to open: the trip waits for it (8 s at most). Starting value, to be measured: no log
    /// times the gate.
    /// </summary>
    public const float StartingGateSeconds = 1f;
    /// <summary>
    /// The steepest climb the mount keeps its full speed on, in degrees (not a time: a forward take-off's ramp is held to it,
    /// <see cref="ForwardTakeOff"/>). The expected value until measured (<see cref="MoveMeasures.ExpectedClimbDegrees"/>).
    /// </summary>
    public const float StartingClimbDegrees = MoveMeasures.ExpectedClimbDegrees;
    /// <summary>A climb handed in is held between these (degrees): a broken measurement never makes the ramps flat or a wall.</summary>
    public const float LeastClimbDegrees = 5f, MostClimbDegrees = 80f;
    /// <summary>A speed handed in below this (or not a number) can't be real: the starting value or this floor is used.</summary>
    public const float SlowestSpeed = 1f;

    /// <summary>The starting values, before anything has been measured.</summary>
    public static TripTimeModel Starting { get; } = new();

    // Every value is made usable as it is handed in: a speed that isn't a number, or is infinite, takes its starting value
    // and one under SlowestSpeed that floor; a time that isn't a number, infinite or below zero its starting value. A broken
    // measurement must never make a leg last forever or turn a score into NaN.
    public float RunSpeed { get; init => field = Speed(value, StartingRunSpeed); } = StartingRunSpeed;
    public float SprintSpeed { get; init => field = Speed(value, StartingSprintSpeed); } = StartingSprintSpeed;
    public float JogSpeed { get; init => field = Speed(value, StartingJogSpeed); } = StartingJogSpeed;
    public float RideSpeed { get; init => field = Speed(value, StartingRideSpeed); } = StartingRideSpeed;
    public float FlySpeed { get; init => field = Speed(value, StartingFlySpeed); } = StartingFlySpeed;
    public float MountSeconds { get; init => field = Time(value, StartingMountSeconds); } = StartingMountSeconds;
    public float TakeOffSeconds { get; init => field = Time(value, StartingTakeOffSeconds); } = StartingTakeOffSeconds;
    /// <summary>
    /// Taking off moving forward (<see cref="ForwardTakeOff"/>), from the first jump to flying: the measured value for a moving take-off
    /// under the game's take-off mode, the standing one's starting value until measured.
    /// </summary>
    public float TakeOffMovingSeconds { get; init => field = Time(value, StartingTakeOffSeconds); } = StartingTakeOffSeconds;
    /// <summary>
    /// How far across the ground a take-off moving forward carries the mount before it flies (yalms): where the forward take-off's ramp
    /// starts to climb (<see cref="ForwardTakeOff"/>). The measured value, <see cref="MoveMeasures.ExpectedMovingTakeOffYalms"/> until then.
    /// </summary>
    public float TakeOffYalms { get; init => field = Time(value, MoveMeasures.ExpectedMovingTakeOffYalms); } = MoveMeasures.ExpectedMovingTakeOffYalms;
    public float LandSeconds { get; init => field = Time(value, StartingLandSeconds); } = StartingLandSeconds;
    public float TeleportSeconds { get; init => field = Time(value, StartingTeleportSeconds); } = StartingTeleportSeconds;
    public float InZoneTeleportSeconds { get; init => field = Time(value, StartingInZoneTeleportSeconds); } = StartingInZoneTeleportSeconds;
    public float JumpSeconds { get; init => field = Time(value, StartingJumpSeconds); } = StartingJumpSeconds;
    public float DropSeconds { get; init => field = Time(value, StartingDropSeconds); } = StartingDropSeconds;
    public float GateSeconds { get; init => field = Time(value, StartingGateSeconds); } = StartingGateSeconds;
    public float ClimbDegrees { get; init => field = float.IsFinite(value) ? Math.Clamp(value, LeastClimbDegrees, MostClimbDegrees) : StartingClimbDegrees; } = StartingClimbDegrees;
    /// <summary>
    /// How long Sprint will last on this plan's first long walk on foot: <see cref="SprintDuration"/> when the game says it is ready
    /// as the plan is asked for (and the character isn't in a fight), else 0, as it is when nobody says (a plan in the lab, a test).
    /// </summary>
    public float SprintSeconds { get; init => field = Time(value, 0); }
    /// <summary>
    /// Jog is on as the plan is asked for (the game side reads its status, or Sprint's, which Jog follows, outside a fight): every walk
    /// on foot is jogged at <see cref="JogSpeed"/> from the start, short ones and those in towns included. False when nobody says (a plan
    /// in the lab, a test): then only the walking after a press of Sprint is jogged, once Sprint has run out.
    /// </summary>
    public bool Jogging { get; init; }

    private static float Speed(float value, float starting) => !float.IsFinite(value) ? starting : MathF.Max(value, SlowestSpeed);
    private static float Time(float value, float starting) => float.IsFinite(value) && value >= 0 ? value : starting;

    /// <summary>
    /// Measured times of the kinds of link (a lift, a shard …), from the first word with the holder to standing at the
    /// far end; a kind not in it takes its starting value, <see cref="NavFilter.InteractionSeconds"/>.
    /// </summary>
    public IReadOnlyDictionary<LinkKind, float>? LinkSeconds { get; init; }

    /// <summary>
    /// A walk of <paramref name="yalms"/> on foot as a trip goes it (<see cref="Estimate"/>'s rule for one walk): sprinted while Sprint lasts
    /// when it is ready and the walk is long enough to press it (<see cref="Trip.SprintFrom"/>), jogged after that and wherever Jog is on,
    /// run otherwise.
    /// </summary>
    public float Walked(float yalms)
    {
        if (!(yalms > 0)) return 0;
        if (SprintSeconds <= 0 || yalms < Trip.SprintFrom) return yalms / (Jogging ? JogSpeed : RunSpeed);
        var sprinted = MathF.Min(yalms / SprintSpeed, SprintSeconds);
        return sprinted + (yalms - sprinted * SprintSpeed) / JogSpeed;
    }

    /// <summary>How long taking a link of this kind takes.</summary>
    public float Link(LinkKind kind)
        => LinkSeconds != null && LinkSeconds.TryGetValue(kind, out var measured) && float.IsFinite(measured) && measured >= 0
            ? measured : NavFilter.InteractionSeconds(kind);

    /// <summary>
    /// What taking this link costs the link search (<see cref="LinkPlanner"/>), in yalms on foot: its time at the ground map's
    /// running speed, as <see cref="NavLink.Cost"/> prices the starting times, so the search and the estimate agree.
    /// </summary>
    public float LinkYalms(NavLink link) => Link(LinkTable.GroundKind(link.Kind)) * NavFilter.RunSpeed;

    /// <summary>
    /// How long a jump, a drop or a plot's gate takes: its length at the pace the character crosses it, and a jump or a
    /// drop at least its time in the air. A jump or a drop is ridden only when it is safe mounted (the trip gets off for any
    /// other); a gate is ridden through on the mount, after the wait for it to open.
    /// </summary>
    public float Crossing(GroundLink crossing, bool mounted)
    {
        var ridden = mounted && (crossing.MountedSafe || crossing.Kind == LinkKind.Door);
        var along = Vector3.Distance(crossing.From, crossing.To) / (ridden ? RideSpeed : RunSpeed);
        return crossing.Kind switch
        {
            LinkKind.Jump => MathF.Max(along, JumpSeconds),
            LinkKind.Drop => MathF.Max(along, DropSeconds),
            LinkKind.Door => GateSeconds + along,
            _ => along,
        };
    }

    /// <summary>
    /// Whether the character is on its mount along each leg of a plan, by the rules <see cref="Estimate"/> prices it by: mounted at
    /// the start or mounting first, on for every flight except a swim, off after a link and after a jump or a drop that isn't safe mounted,
    /// and on again after a link where the rest is worth it (<see cref="RidesAgain"/>).
    /// </summary>
    internal static bool[] MountedOn(TripPlan plan, TripRequest request)
    {
        var on = new bool[plan.Legs.Count];
        var mounted = request.Mounted || plan.MountFirst;
        for (var i = 0; i < on.Length; i++)
        {
            var leg = plan.Legs[i];
            if (leg.RequiresMount || !mounted && i > 0 && plan.Legs[i - 1].Kind == LegKind.Link && RidesAgain(plan.Legs, i, request)) mounted = true;
            on[i] = mounted;
            if (leg.Kind == LegKind.Link) mounted = false;
            else if (leg is { Kind: LegKind.Crossing, Crossing: { } crossing } && !crossing.MountedSafe && crossing.Kind is LinkKind.Jump or LinkKind.Drop)
                mounted = false;
        }
        return on;
    }

    /// <summary>
    /// Whether a trip put down by a link (a lift, a ferry, a door) in front of leg <paramref name="from"/> mounts again there: it may mount,
    /// and what it goes on the ground up to the next link, flight or ledge the mount doesn't take is as long as a trip mounts for at its
    /// start (<see cref="TripPlanner.RideFrom"/>). The estimate asks it, and the trip once more at the landing (<see cref="TripDriver.LinkTaken"/>).
    /// </summary>
    internal static bool RidesAgain(IReadOnlyList<TripLeg> legs, int from, TripRequest request)
    {
        // A gate or a ledge straight after the link is crossed first.
        if (!request.MayMount || legs[from].Kind != LegKind.Walk) return false;
        var yalms = 0f;
        for (var i = from; i < legs.Count && yalms < TripPlanner.RideFrom; i++)
        {
            var leg = legs[i];
            if (leg.Kind is LegKind.Link or LegKind.Fly
                || leg is { Kind: LegKind.Crossing, Crossing: { MountedSafe: false, Kind: LinkKind.Jump or LinkKind.Drop } }) break;
            yalms += leg.Length;
        }
        return yalms >= TripPlanner.RideFrom;
    }

    /// <summary>
    /// The plan with each leg's time and the plan's estimate: walked at running speed (sprinted while Sprint lasts, jogged once Jog is on:
    /// <see cref="Jogging"/>, or after Sprint has run out), ridden at riding speed (while the
    /// character is on its mount: mounted at the start, mounting first or again after a link, until a link or a crossing that isn't safe
    /// mounted gets it off), flown at flying speed; plus mounting first, the take-off of a flight from the ground (a forward one: its ground
    /// run ridden and the moving take-off, which covers the way to the lift-off) and the
    /// landing of a flight that lands. A failed plan takes no time. The plan keeps the model and the request, so a plan whose
    /// legs change afterwards (<see cref="TripPlan.CheckFlightStart"/>) is estimated again alike.
    /// </summary>
    public TripPlan Estimate(TripPlan plan, TripRequest request)
    {
        if (plan.Failure != null) return plan;
        var times = new TripSeconds();
        var legs = new TripLeg[plan.Legs.Count];
        var mounted = request.Mounted;
        var inAir = request.InAir;
        var ridden = MountedOn(plan, request);
        var sprint = SprintStretch(plan, request, ridden);
        var sprintLeft = SprintSeconds;
        // Jog: on from the start, or from where Sprint runs out (the game grants it then); it has no timer.
        var jogging = Jogging;
        if (plan.MountFirst && !mounted)
        {
            times.Add(TripTimeKind.Mount, MountSeconds);
            mounted = true;
        }
        for (var i = 0; i < legs.Length; i++)
        {
            var leg = plan.Legs[i];
            float seconds;
            // Mounting again after a link.
            if (ridden[i] && !mounted && leg.Kind is LegKind.Walk or LegKind.Crossing)
            {
                times.Add(TripTimeKind.Mount, MountSeconds);
                mounted = true;
            }
            switch (leg.Kind)
            {
                case LegKind.Fly:
                    if (leg.RequiresMount && !mounted)
                    {
                        times.Add(TripTimeKind.Mount, MountSeconds);
                        mounted = true;
                    }
                    if (!inAir && leg.Ramp is { } ramp)
                    {
                        // Taking off forward: the ground run ridden, then the moving take-off, which covers the way to the lift-off.
                        var hop = Vector3.Distance(leg.Points[ramp.Spot], leg.Points[ramp.Lift]);
                        times.Add(TripTimeKind.TakeOff, ramp.Run / RideSpeed + TakeOffMovingSeconds);
                        seconds = MathF.Max(0, leg.Length - ramp.Run - hop) / FlySpeed;
                    }
                    else
                    {
                        if (!inAir) times.Add(TripTimeKind.TakeOff, TakeOffSeconds);
                        seconds = leg.Length / FlySpeed;
                    }
                    times.Add(TripTimeKind.Fly, seconds);
                    // The first press of Dismount brings the mount down; the character stays on it.
                    if (leg.Land) times.Add(TripTimeKind.Land, LandSeconds);
                    inAir = !leg.Land;
                    break;
                case LegKind.Link:
                    seconds = leg.Link is { } link ? Link(LinkTable.GroundKind(link.Kind)) : 0f;
                    times.Add(TripTimeKind.Link, seconds);
                    // The trip gets off the mount to take a link.
                    mounted = false;
                    break;
                case LegKind.Crossing when leg.Crossing is { } crossing:
                    seconds = Crossing(crossing, mounted);
                    times.Add(TripTimeKind.Crossing, seconds);
                    if (!crossing.MountedSafe && crossing.Kind is LinkKind.Jump or LinkKind.Drop) mounted = false;
                    // Sprint runs on while a ledge is crossed.
                    if (sprint is { } across && i >= across.From && i <= across.To)
                    {
                        sprintLeft = MathF.Max(0, sprintLeft - seconds);
                        if (sprintLeft <= 0) jogging = true;
                    }
                    break;
                default:
                    if (!ridden[i] && sprint is { } on && i >= on.From && i <= on.To && sprintLeft > 0)
                    {
                        // Sprinted while it lasts; Jog follows for the rest.
                        var sprinted = MathF.Min(leg.Length / SprintSpeed, sprintLeft);
                        sprintLeft -= sprinted;
                        if (sprintLeft <= 0) jogging = true;
                        seconds = sprinted + (leg.Length - sprinted * SprintSpeed) / (jogging ? JogSpeed : RunSpeed);
                    }
                    else seconds = leg.Length / (ridden[i] ? RideSpeed : jogging ? JogSpeed : RunSpeed);
                    if (ridden[i]) seconds += leg.ShortcutTurnSeconds;
                    times.Add(ridden[i] ? TripTimeKind.Ride : TripTimeKind.Walk, seconds);
                    break;
            }
            // Sprint pressed on this stretch runs out after it at the latest (the estimate counts none of it beyond): Jog from there.
            if (sprint is { } pressed && i == pressed.To) jogging = true;
            legs[i] = leg with { Seconds = seconds };
        }
        return plan with { Legs = legs, Estimate = times, Times = this, EstimatedFor = request };
    }

    /// <summary>
    /// The legs (first to last, by index) of the stretch of walking on foot the trip presses Sprint on, by its own rules
    /// (<see cref="Trip.SprintFrom"/>): the first run of walks and ledges on foot with at least that much walking, or with
    /// <see cref="Trip.SprintReach"/> when it ends hard (at a jump or a drop, which end the stretch, or at an exact end, whose last
    /// <see cref="Trip.SprintNotNear"/> yalms are left out), and no flight after it (the mount is coming). Null when Sprint isn't ready
    /// (<see cref="SprintSeconds"/> 0), a ride follows the walk (<see cref="TripRequest.RideFollows"/>) or no stretch qualifies. Once a
    /// plan: its recast is a minute.
    /// </summary>
    private (int From, int To)? SprintStretch(TripPlan plan, TripRequest request, bool[] ridden)
    {
        if (SprintSeconds <= 0 || request.RideFollows) return null;
        var legs = plan.Legs;
        for (var from = 0; from < legs.Count; from++)
        {
            if (legs[from].Kind is not (LegKind.Walk or LegKind.Crossing) || ridden[from] || legs[from].Kind == LegKind.Crossing && Trip.EndsSprint(legs[from])) continue;
            var to = from;
            var yalms = 0f;
            var hard = false;
            for (; to < legs.Count && legs[to].Kind is LegKind.Walk or LegKind.Crossing && !ridden[to]; to++)
            {
                var leg = legs[to];
                if (leg.Kind == LegKind.Crossing && Trip.EndsSprint(leg))
                {
                    hard = true;
                    break;
                }
                if (Trip.EndsSprint(leg))
                {
                    // Walked off a ledge: the walk up to its edge counts, and the stretch ends with this leg.
                    yalms += Trip.Along(leg.Points, 0, leg.Drop);
                    hard = true;
                    to++;
                    break;
                }
                yalms += leg.Length;
            }
            for (var k = to; k < legs.Count; k++)
                if (legs[k].Kind == LegKind.Fly) return null;
            if (!hard && to == legs.Count && request.PreciseEnd)
            {
                yalms -= Trip.SprintNotNear;
                hard = true;
            }
            if (yalms >= (hard ? Trip.SprintReach : Trip.SprintFrom)) return (from, to - 1);
            from = to - 1;
        }
        return null;
    }
}
