using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>Why a trip ended without arriving, as the callers read it.</summary>
/// <param name="Text">A plain sentence for the player.</param>
/// <param name="Retryable">It passes (a zone change, a cutscene, the map still being built, a busy moment): asking again shortly may work.</param>
/// <param name="ByPlayer">The player stopped it (moved the character, or asked it to stop).</param>
/// <param name="MapAnswer">The planner found no way to the goal on the map: asked again from about here, it says the same.</param>
/// <param name="SteeringRequest">The route that yielded to outside movement input, if any.</param>
/// <param name="SteppedAside">Before it stopped, the trip stepped aside and worked out a new way on its own (its stuck guard).</param>
/// <param name="NoHeadway">The character could not move on, including a ground start blocked on a prop. A mounted corner times out by progress: its clock starts over whenever the gap to the corner closes (or the corner changes), so short strides at a low frame rate still count.</param>
/// <param name="LandingRefused">Both attempts to find a landing ended with the mount still in the air.</param>
/// <param name="TakeOffRefused">The game refused a launch on known ground. Travel owns the one retry, even after a pre-flight walk to a clear take-off; the ground fallback plan after that walk is limited to one plan, so a second refusal ends the trip.</param>
public sealed record NavFailure(string Text, bool Retryable = false, bool ByPlayer = false, ulong? MapRequest = null, bool MapAnswer = false,
    bool SteppedAside = false, ulong? SteeringRequest = null, bool NoHeadway = false, bool LandingRefused = false, bool TakeOffRefused = false)
{
    public bool MapExpiredFor(ulong? request) => Retryable && MapRequest.HasValue && MapRequest == request;
    internal bool FlightOnlyRefusal { get; init; }
    /// <summary>Something pushed the character towards an edge, and it stopped there: the same way again would lead straight back into that.</summary>
    internal bool AtAnEdge { get; init; }
    /// <summary>The map has no ground near the goal at all (<see cref="TripPlan.GoalOffGround"/>).</summary>
    internal bool GoalOffGround { get; init; }
    /// <summary>A link failed, and the trip had no way without it.</summary>
    internal bool LinkFailed { get; init; }
    internal bool GroundRefusal => MapAnswer && !FlightOnlyRefusal && !TakeOffRefused && !LandingRefused && !ByPlayer && !Retryable;
}

/// <summary>How a trip ended: arrived, or with a failure.</summary>
/// <param name="ShortBy">Arrived as close as the map gets: the goal itself is this far on, out of reach (0: it got there).</param>
/// <param name="Asides">How many times the trip stepped aside and worked out a new way (its stuck guard) before it ended.</param>
public sealed record NavEnd(bool Arrived, NavFailure? Failure, float ShortBy = 0, int Asides = 0)
{
    public string Text => Failure?.Text ?? (ShortBy > 0 ? L($"Stopped {ShortBy:0.0} yalms short of the goal.") : L("Arrived."));
}

/// <summary>The last trip ended as close as the map gets to <paramref name="Goal"/>: at <paramref name="End"/>, <paramref name="By"/> yalms short of it.</summary>
public sealed record NavShort(Vector3 Goal, Vector3 End, float By, double At, bool MayFly, LinkRules Links);

/// <summary>What the movement hooks saw of the game's own movement input while a trip ran.</summary>
public enum InputSeen : byte
{
    None,
    /// <summary>Input with a movement key, the stick or auto-run held: the player.</summary>
    Player,
    /// <summary>Input with none of those held: something else (another plugin) put it in.</summary>
    Other,
}

/// <summary>What the game side reads each frame for the driver.</summary>
/// <param name="Present">Logged in, the character there.</param>
/// <param name="Loading">Between areas.</param>
/// <param name="Talking">Busy with an event or someone's talk: the trip waits (a minute at most).</param>
/// <param name="Casting">Casting: nothing moves (a minute at most, shared with talking).</param>
/// <param name="Refusal">A state navigation doesn't move the character in (PvP, a duty, crafting, gathering, fishing).</param>
/// <param name="InjectedLastFrame">The hooks put the trip's input in on the last frame.</param>
public readonly record struct NavWorld(
    TripSense Character,
    uint Territory,
    bool HookFault = false,
    bool Present = true,
    bool Loading = false,
    bool Cutscene = false,
    bool KnockedOut = false,
    bool Talking = false,
    bool Casting = false,
    NavFailure? Refusal = null,
    InputSeen Input = InputSeen.None,
    bool InjectedLastFrame = false);

/// <summary>What the game side does this frame.</summary>
/// <param name="Hooks">The movement hooks are on (false: off, nothing put in).</param>
/// <param name="Move">Put the heading (and pitch) in this frame.</param>
/// <param name="Plan">Work this out on the thread pool and hand it to <see cref="TripDriver.Planned"/>.</param>
/// <param name="ResetIdle">The character moved on our input last frame: its idle timers start over.</param>
/// <param name="Take">Take this link now and say how it went (<see cref="TripDriver.LinkTaken"/>, <see cref="TripDriver.LinkFailed"/>).</param>
/// <param name="Creep">The input is a creep (<see cref="TripOrder.Creep"/>): pushed only <see cref="Trip.CreepInput"/> of the way.</param>
/// <param name="Lift">A straight climb or dive (<see cref="TripOrder.Lift"/>): only up or down is put in, no push along the heading.</param>
public readonly record struct DriverOrder(bool Hooks, bool Move, float Heading, float Pitch, TripPress Press, TripRequest? Plan, bool ResetIdle,
    NavLink? Take = null, GroundLink? Rejected = null, bool ObservedCrossingFailure = false, bool Creep = false, bool Lift = false)
{
    public static DriverOrder Off => default;
}

public enum GoResult : byte
{
    /// <summary>A new trip: its way is to be worked out.</summary>
    Started,
    /// <summary>The trip going on already goes there.</summary>
    Same,
    /// <summary>The trip going on takes the new goal; its new way is to be worked out while it keeps moving.</summary>
    Retargeted,
    /// <summary>Not now (<see cref="TripDriver.Failure"/> says why).</summary>
    Refused,
    /// <summary>
    /// The last trip there ended as close as the map gets, where the character still stands, a moment ago: nothing new is
    /// started (the way would be the same); <see cref="TripDriver.Short"/> says how far short.
    /// </summary>
    AsCloseAsItGets,
}

/// <summary>
/// Provenance's navigation frame by frame, without the game: starts, re-aims and ends trips (<see cref="Trip"/>), and says
/// each frame whether the movement hooks are on and what they put in. The hooks are on only while a trip is under way
/// and has started moving or lining up a flight. A trip ends with a kept reason (<see cref="Failure"/>, until
/// the next trip starts) on the player's own input, another plugin steering, a switch-off, a hook error, a zone change,
/// a cutscene, a knock-out or a refusal; talking to someone or a cast holds it (a minute at most for talking). While a
/// link is taken, its talk, its loading screen and its scene are part of it and stop nothing (the link is bounded on its
/// own). The idle timers start over only on frames the character really moved on our input.
/// </summary>
public sealed class TripDriver
{
    /// <summary>A trip waits this long at most while the character talks to someone or casts.</summary>
    public static readonly TimeSpan BusyLimit = TimeSpan.FromMinutes(1);
    /// <summary>A trip asked for again to within its range of the same place (at least this, at most <see cref="SameMost"/>) carries on.</summary>
    internal const float SameLeast = 0.75f;
    private const float SameMost = 3f;
    /// <summary>A new goal this near the old one re-aims the trip going on instead of starting a new one.</summary>
    internal const float RetargetReach = 15f;
    /// <summary>The character moved at least this since the last frame.</summary>
    private const float Moved = 0.02f;
    /// <summary>
    /// A landing the game refused is handed to the next trip in the same zone whose goal lies this near it, or near the goal it was
    /// refused for (yalms; a goal in a building has its landings further off), within <see cref="RefusedHold"/> seconds: the crafter's
    /// own way down to the nearest ground asks for the same spot again.
    /// </summary>
    private const float RefusedNear = 10f;
    private const double RefusedHold = 300;
    /// <summary>
    /// Asked again for a goal the last trip ended short of, from within this of where it ended and within
    /// <see cref="ShortHold"/>: no new trip (a caller asking every frame plans at most once a second).
    /// </summary>
    private const float ShortStay = 1f;
    private const double ShortHold = 1.0;

    private readonly OpenAhead? openAhead;
    private readonly GroundTo? groundTo;
    private readonly Solid? solid;
    private readonly TripLearning? learning;
    private readonly MoveMeasures? measures;
    private readonly SpeedBook? speeds;
    private readonly RefusedLandings? refusals;
    private readonly Func<long> unixSeconds;
    /// <summary>The persisted refusals count for a goal this near their spot (across): landings lie within the walking window and the search across from the goal.</summary>
    internal const float RefusalsNear = 40f;
    /// <summary>The character the trip under way is for (its content id; 0: unknown): its speeds go into the book under it.</summary>
    private ulong character;
    private readonly Random seeds;
    /// <summary>
    /// The steps aside taken by this driver's trips to <see cref="asidesGoal"/> so far: in exact mode the next trip there
    /// steps to the other side. A new goal starts again from none, so one exact trip doesn't depend on earlier ones.
    /// </summary>
    private int asides;
    private Vector3? asidesGoal;
    private const double ShortcutRetrySeconds = 60;
    private readonly List<(ulong Character, uint Zone, double At)> shortcutSnags = [];
    // The last trip's character and territory remain current until the next Go. Only Travel's re-issue straight after the
    // trip ended inherits its snag (within FinishedSnagCarry seconds of the end), never a later trip to the same goal.
    private (TripRequest Request, double At, double EndedAt)? finishedSnag;
    internal const double FinishedSnagCarry = 5;
    internal static bool RecentSnag(double at, double now) => now - at is >= 0 and <= ShortcutRetrySeconds;

    // The game can report 0 while loading. Only fill a missing identity during
    // the same active trip. Never infer the owner of a completed anonymous trip.
    internal bool NeedsCharacter => character == 0 && Busy || finishedSnag.HasValue;

    internal void ResolveCharacter(ulong id, uint zone, double now)
    {
        // A frame that reads no character (0, while loading) says nothing about who is playing.
        if (finishedSnag.HasValue && id != 0 && (id != character || zone != territory)) finishedSnag = null;
        if (id == 0 || character != 0 || !Busy || zone != territory) return;
        character = id;
        trip!.ZoneSnagAt = BlockedAt(id, zone, now);
    }

    private double? BlockedAt(ulong owner, uint zone, double now)
    {
        foreach (var snag in shortcutSnags)
            if (snag.Character == owner && snag.Zone == zone && RecentSnag(snag.At, now)) return snag.At;
        return null;
    }

    /// <summary>The last landing the game refused one of this driver's trips, the other one it refused that trip (null: none), where that trip was going, the zone and when (null: none).</summary>
    private (Vector3 Spot, Vector3? Again, Vector3 Goal, uint Zone, double At)? refused;
    private double lastNow = double.NaN;
    /// <summary>Where a trip stopped at an edge, and the zone, until one ends or sets off elsewhere (null: none did).</summary>
    private (Vector3 At, uint Zone)? edgeStop;
    private bool AtEdgeStop(Vector3 at, uint zone) => edgeStop is { } edge && edge.Zone == zone && Vector3.Distance(edge.At, at) <= Trip.SamePlace;
    private Trip? trip;
    private ulong requestNumber;
    private ulong? playerWindowRequest;
    private uint territory;
    private bool hooks;
    private double busySince = double.NaN;
    private Vector3? lastPosition;
    private NavEnd? ended;
    private string? endedTimes;
    private string? endedMeasures;

    /// <param name="measures">The movement values measured on this PC: each trip's samples go into it when it ends.</param>
    /// <param name="speeds">The riding and flying speeds per character and zone: each trip's steady stretches go into it when it ends.</param>
    /// <param name="refusals">The landings the game refused, kept between sessions: each trip is told those near its goal, and adds those it was refused.</param>
    /// <param name="unixSeconds">The clock the refusals are dated by (Unix seconds).</param>
    public TripDriver(OpenAhead? openAhead = null, int seed = 0, TripLearning? learning = null, MoveMeasures? measures = null,
        SpeedBook? speeds = null, RefusedLandings? refusals = null, Func<long>? unixSeconds = null, GroundTo? groundTo = null, Solid? solid = null)
    {
        this.groundTo = groundTo;
        this.solid = solid;
        this.refusals = refusals;
        this.unixSeconds = unixSeconds ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        this.openAhead = openAhead;
        this.learning = learning;
        this.measures = measures;
        this.speeds = speeds;
        seeds = new Random(seed);
    }

    /// <summary>
    /// Exact mode (<c>/prov nav exact on</c>, for the session only): trips asked for from now on are planned without
    /// variation; the trip under way keeps what it started with.
    /// </summary>
    public bool Exact { get; set; }

    /// <summary>The trip under way (or just over), for the bug report.</summary>
    public Trip? Trip => trip;

    public bool Busy => trip is { Over: false };

    /// <summary>The request moving the character. Another call to Go takes ownership even when it reuses the same path.</summary>
    public ulong? ActiveRequest => Busy ? requestNumber : null;

    /// <summary>The link's dialogue for this request, including a foreign window left open when its trip ended.</summary>
    public LinkEventState LinkEventFor(ulong? request, NavLink? interactedLink)
    {
        if (!request.HasValue || request != requestNumber) return LinkEventState.None;
        if (request == playerWindowRequest) return LinkEventState.LeftForPlayer;
        return interactedLink != null && trip is { Phase: TripPhase.Link } && ReferenceEquals(trip.Legs[trip.Leg].Link, interactedLink)
            ? LinkEventState.Taking : LinkEventState.None;
    }

    private bool targetMoved;
    private bool Pursuing => targetMoved || trip is { HasOwnSnag: true };

    public bool AtLinkFor(ulong? request) => request == ActiveRequest && trip is { LinkUnderWay: true };

    // Ordinary trips leave dismounting and busy waits to the link. A pursuit
    // can still turn away until the game has taken over.
    internal bool HoldAtLinkFor(ulong? request, bool moved) => Pursuing || moved
        ? AtLinkFor(request)
        : request.HasValue && request == ActiveRequest && trip is { Phase: TripPhase.Link };

    internal bool HoldForTransfer(bool moved) => (Pursuing || moved) && trip is { Over: false, TransferUnderWay: true };

    public bool Pathfinding => trip is { Phase: TripPhase.Planning or TripPhase.Replanning };

    /// <summary>Let a pending plan or the trip's own detour follow the new goal.</summary>
    internal bool KeepForRetarget(ulong? request, Vector3 goal, RouteFloor floor)
    {
        if (!request.HasValue || request != ActiveRequest) return false;
        if (Pathfinding) return true;
        return floor == RouteFloor.Exact && trip is { HasOwnSnag: true } current
            && Vector3.Distance(current.Request.To, goal) <= RetargetReach;
    }

    /// <summary>A redirect keeps the trip: only its goal, range, rise and floor change, never how it may travel or end.</summary>
    private static bool SameWayOfTravel(TripRequest old, TripRequest next) =>
        old.MayFly == next.MayFly && old.MayMount == next.MayMount && old.PreciseEnd == next.PreciseEnd && old.VariedEnd == next.VariedEnd
        && old.EndRange == next.EndRange && old.RideFollows == next.RideFollows && old.ExactLanding == next.ExactLanding
        && old.LandOnGoal == next.LandOnGoal && old.LandIn == next.LandIn && old.WalkOff == next.WalkOff;

    /// <summary>The trip moving the character for <paramref name="request"/> can take another goal without stopping (<see cref="Trip.CanRedirect"/>).</summary>
    public bool CanRedirect(ulong? request) => request.HasValue && request == ActiveRequest && trip is { Over: false, CanRedirect: true };

    // Departure and nearby players are sampled afresh when Travel issues the next walk.
    private static bool OnlyTravelModeChanged(TripRequest old, TripRequest next) =>
        (old.RideFollows != next.RideFollows || old.MayFly != next.MayFly)
        && old with
        {
            RideFollows = next.RideFollows, MayFly = next.MayFly, From = next.From,
            Mounted = next.Mounted, Flying = next.Flying, Diving = next.Diving, Occupied = next.Occupied,
        } == next;

    /// <summary>Why the last trip ended without arriving; kept until a new trip starts.</summary>
    public NavFailure? Failure { get; private set; }

    /// <summary>The last trip ended as close as the map gets to its goal (the goal itself out of reach); kept until a new trip starts.</summary>
    public NavShort? Short { get; private set; }

    /// <summary>
    /// A trip to <paramref name="r"/>.To: the one going on when it goes there already (or re-aimed when the goal moved a
    /// little), else a new one. <paramref name="refusal"/>: navigation doesn't move the character now. <paramref name="character"/>:
    /// the character's content id (0: unknown), the key its speeds are kept under in the speed book. Travel supplies
    /// <paramref name="continuing"/> only when following the same target, even if it needs a whole new route.
    /// </summary>
    /// <param name="redirect">
    /// The caller's goal changed for another while the trip moves (a quest's target came into view on the way to its marker): the trip
    /// under way takes it however far it is, its rise and range included, as long as how it may travel stays the same
    /// (<see cref="Trip.Redirect"/>); otherwise as any other request.
    /// </param>
    /// <param name="misses">The ledges missed so far for whoever asks (Travel, once per goal an activity gave it); null: the count of a trip under way
    /// to about there goes on (a caller of its own, such as a hunter, asks again and again for an enemy that moves), else it starts with this trip.</param>
    public (GoResult Result, TripRequest? Plan) Go(TripRequest r, uint zone, double now, NavFailure? refusal = null, bool waitingForMap = false,
        ulong character = 0, ulong? continuing = null, bool targetMoved = false, bool redirect = false, TripMisses? misses = null)
    {
        // A final link can finish after Tick, before Travel asks for the next walk.
        if (trip is { Over: true, HasOwnSnag: true }) Finish(now, r.From);
        var matches = continuing == null || continuing == ActiveRequest;
        var keepRoute = continuing == null || KeepForRetarget(continuing, r.To, r.Floor);
        requestNumber++;
        playerWindowRequest = null;
        if (refusal != null)
        {
            End(refusal, now);
            finishedSnag = null;
            Failure = refusal;
            return (GoResult.Refused, null);
        }

        double? snagAt = matches && zone == territory && character == this.character
            && finishedSnag is { } last && now - last.EndedAt is >= 0 and <= FinishedSnagCarry && OnlyTravelModeChanged(last.Request, r)
            ? last.At : null;
        finishedSnag = null;
        var pursuit = false;
        if (matches && trip is { Over: false } running && zone == territory && running.Request.Links == r.Links
            && (character == 0 || this.character == 0 || this.character == character))
        {
            var old = running.Request;
            var foundTarget = old.Floor == RouteFloor.Nearby && r.Floor == RouteFloor.Exact;
            var modeChange = running.HasOwnSnag && OnlyTravelModeChanged(old, r);
            if (continuing.HasValue || modeChange)
            {
                snagAt = running.ShortcutSnagAt;
                pursuit = continuing.HasValue && (this.targetMoved || targetMoved);
                if (character == 0) character = this.character;
            }
            // A new caller can replace an anonymous trip. Only a reused route
            // belongs to the character we just learned about.
            (GoResult, TripRequest?) Reuse(GoResult result, TripRequest? plan)
            {
                if (result == GoResult.Retargeted && targetMoved) this.targetMoved = true;
                ResolveCharacter(character, zone, now);
                if (misses != null) running.Misses = misses;
                return (result, plan);
            }

            running.CheckShortcutTime(now);
            if (redirect && SameWayOfTravel(old, r) && running.Redirect(r))
                return Reuse(GoResult.Retargeted, running.Request);
            var off = Vector3.Distance(old.To, r.To);
            var initial = running.Phase == TripPhase.Planning;
            var floorChanged = old.Floor != r.Floor;
            if (old.Floor != RouteFloor.Exact && (!floorChanged || foundTarget && !initial))
            {
                var hint = old.FloorHint ?? old.To;
                var fromMarker = Vector2.Distance(new(hint.X, hint.Z), new(r.To.X, r.To.Z));
                off = foundTarget ? Math.Min(off, fromMarker) : fromMarker;
            }
            // A re-aimed request keeps the old one's end setting, so a different one (varied or not, the caller's reach, how far above or
            // below counts as there, the area it lands in) is a new trip.
            var sameMode = (keepRoute || foundTarget) && old.MayFly == r.MayFly && old.PreciseEnd == r.PreciseEnd
                && old.MayMount == r.MayMount && old.VariedEnd == r.VariedEnd
                && old.EndRange == r.EndRange && old.RideFollows == r.RideFollows && old.Rise == r.Rise && old.LandIn == r.LandIn;
            var sameWithin = r.PreciseEnd ? r.Range : Math.Clamp(r.Range, SameLeast, SameMost);
            // The caller wants to come nearer than it asked for before (from casting range to melee). A trip walking or flying along its
            // way takes that like a goal that moved; in any other step it carries on with the range it has. A wider range changes nothing.
            var nearer = !r.PreciseEnd && r.Range < old.Range - 0.01f;
            var sameRadius = r.PreciseEnd ? old.Range == r.Range
                : !(nearer && r.Floor == RouteFloor.Exact && running.Phase is TripPhase.Walk or TripPhase.Cruise);
            var canReuse = sameMode && (!initial || off <= RetargetReach);
            if (canReuse && initial)
            {
                var window = running.InitialPlanWindow.WithWaitLimit(now, r.MapWaitSeconds);
                if (window != running.InitialPlanWindow || off > sameWithin || floorChanged || nearer || waitingForMap && (off > 0 || old.Range != r.Range))
                {
                    running.UpdatePlanningRequest(r, window);
                    return Reuse(GoResult.Retargeted, running.SearchRunning ? null : r);
                }
            }
            if (canReuse && !floorChanged && sameRadius && off <= sameWithin) return Reuse(GoResult.Same, null);
            // The target came into view where its marker is (measured straight, height included: a node on the floor above isn't there).
            // A search for it would find the way under way again, and stop the character for that.
            if (foundTarget && canReuse && sameRadius && Vector3.Distance(old.To, r.To) <= sameWithin && running.KeepWayFor(r))
                return Reuse(GoResult.Same, null);
            // A deferred marker keeps its provisional position until the next query resolves the floor.
            if (running.DeferForLanding(r)) return Reuse(GoResult.Retargeted, null);
            var movingTarget = sameMode && r.Floor == RouteFloor.Exact && old.Floor is RouteFloor.Exact or RouteFloor.Nearby
                && off <= RetargetReach;
            if (movingTarget && running.HasOwnSnag
                && (running.Phase is TripPhase.StepAside or TripPhase.Replanning || running.WaitingAtOldEntrance(r.From)))
            {
                // A step asks for the latest goal once it ends. While waiting for the
                // map, update that goal. A released search can re-aim in PlannedFor.
                running.UpdatePlanningRequest(r);
                return Reuse(GoResult.Retargeted, running.WaitingForReplanMap ? r : null);
            }
            var followTransfer = pursuit || continuing.HasValue && running.HasOwnSnag;
            if ((followTransfer || movingTarget && running.HasOwnSnag) && running.DeferUntilTransferEnds(r))
                return Reuse(GoResult.Retargeted, null);
            if (followTransfer && running.NearPad(r.From))
            {
                running.FollowPreviousRoute(r);
                return Reuse(GoResult.Retargeted, r);
            }
            if (movingTarget && running.HasOwnSnag && running.CanWaitAtEntrance && running.Phase != TripPhase.Walk)
            {
                running.WaitForNewStart(now);
                running.UpdatePlanningRequest(r);
                return Reuse(GoResult.Retargeted, r);
            }
            if (movingTarget && running.Retarget(r.To, r.Range, r.Rise))
            {
                var plan = running.Request with { From = r.From, Mounted = r.Mounted, Flying = r.Flying, Diving = r.Diving,
                    Floor = RouteFloor.Exact, FloorHint = null, Occupied = running.HasOwnSnag ? r.Occupied : old.Occupied };
                if (foundTarget || running.HasOwnSnag) running.UpdatePlanningRequest(plan);
                return Reuse(GoResult.Retargeted, running.HasOwnSnag && running.QueryPending ? null : plan);
            }
        }
        if (!snagAt.HasValue && !r.PreciseEnd && trip is not { Over: false } && Short is { } near && near.MayFly == r.MayFly
            && near.Links == r.Links && Vector3.Distance(near.Goal, r.To) <= Math.Clamp(r.Range, SameLeast, SameMost)
            && Vector3.Distance(near.End, r.From) <= ShortStay && now - near.At < ShortHold && zone == territory)
            return (GoResult.AsCloseAsItGets, null);
        if (trip is { Over: false } before && zone == territory && Vector3.Distance(before.Request.To, r.To) <= RetargetReach) misses ??= before.Misses;
        End(null, now, TripEnd.Replaced);
        Failure = null;
        ended = null;
        Short = null;
        territory = zone;
        this.character = character;
        busySince = double.NaN;
        if (asidesGoal is not { } goal || Vector3.Distance(goal, r.To) > SameLeast) asides = 0;
        asidesGoal = r.To;
        var recent = refused is { } no && no.Zone == zone && now - no.At <= RefusedHold ? refused : null;
        bool NearGoal(Vector3 spot) => Vector3.Distance(spot, r.To) <= RefusedNear;
        Vector3? refusedBefore = recent is { } one && (NearGoal(one.Goal) || NearGoal(one.Spot)) ? one.Spot : null;
        lastNow = now;
        targetMoved = pursuit;
        var known = refusals?.Near(zone, r.To, RefusalsNear, unixSeconds()) ?? [];
        // The second landing refused on one trip is kept away from the next time too, without waiting for the store's own count. It was
        // tried for the same goal as the first, however far off it lay.
        if (recent?.Again is { } again && (refusedBefore != null || NearGoal(again))) known = [.. known, again];
        if (!AtEdgeStop(r.From, zone)) edgeStop = null;
        trip = new Trip(r, seeds.Next(), openAhead, Exact, asides, refusedBefore, known.Length > 0 ? known : null, groundTo, solid)
        {
            ZoneSnagAt = BlockedAt(character, zone, now),
            FromAnEdge = edgeStop != null,
            Misses = misses ?? new(),
        };
        trip.Begin(now, snagAt);
        return (GoResult.Started, r);
    }

    /// <summary>The way worked out for the trip (the first, after a step aside, or for a new goal).</summary>
    public void Planned(TripPlan plan, double now) => trip?.Planned(plan, now);

    /// <summary>A completed worker can publish only to the trip and destination it was started for.</summary>
    internal bool PlannedFor(TripRequest owner, TripPlan plan, RoutePlanWindow window, double now, out TripRequest? reaim,
        bool inAir, Vector3? position = null)
    {
        reaim = null;
        if (trip is not { Over: false } current || !current.OwnsQuery(owner)) return false;
        if (window.Remaining(now) == TimeSpan.Zero)
        {
            current.CancelQuery();
            PlanningExpired(now, window);
            return false;
        }
        var oldGoal = !ReferenceEquals(current.Request, owner) && !ReachesLatest(plan, current.Request);
        var here = position ?? lastPosition ?? owner.From;
        // Results arrive before Tick observes a pad carrying us away from this departure.
        if (current.FollowingPreviousRoute && current.OnPad(here)) return false;
        if (oldGoal && current.HasOwnSnag && current.CheckArrivalNextTick(plan, here, inAir, now, window)) return false;
        // While a detour still moves us, wait for the latest answer. An
        // ordinary walk only needs a new departure check at a held entrance.
        var following = current.FollowingPreviousRoute;
        var leftRoute = !oldGoal && following
            && (current.HasOwnSnag || current.Phase == TripPhase.Replanning || current.CanWaitAtEntrance)
            && !TripPlanner.CanJoinGroundRoute(plan, here);
        var obsolete = oldGoal && (current.HasOwnSnag && following || !CanAdvance(plan, owner, here, current.HasOwnSnag));
        if (leftRoute || obsolete || ContainsBlockedShortcut(current, plan, now))
        {
            current.CancelQuery();
            if (window.CanRetry(now))
            {
                if (leftRoute) current.WaitForNewStart(now);
                reaim = current.Request;
            }
            else PlanningExpired(now, window);
            return false;
        }
        if (oldGoal)
        {
            reaim = current.Request;
            current.UpdatePlanningRequest(owner);
            current.Planned(plan, now);
            current.FollowPreviousRoute(reaim);
            return true;
        }
        var id = ActiveRequest;
        current.Planned(plan, now);
        if (current.Phase == TripPhase.Failed && plan is { NeedsTiles: true, Failure: { } reason })
            End(new NavFailure(reason, Retryable: true, MapRequest: id), now);
        return true;
    }

    // The block may have changed since the search started, e.g. on learning the character.
    private static bool ContainsBlockedShortcut(Trip current, TripPlan plan, double now)
    {
        if (!current.HasOwnSnag && (current.ZoneSnagAt is not { } at || !RecentSnag(at, now))) return false;
        foreach (var leg in plan.Legs)
            if (leg.HasShortcut) return true;
        return false;
    }

    // A route to an old target is only an interim step. After a snag,
    // a leg we would finish immediately cannot advance the recovery.
    private static bool CanAdvance(TripPlan plan, TripRequest owner, Vector3 here, bool recovery)
    {
        if (plan.Failure != null || plan.Legs.Count == 0 || plan.Legs[^1].Points.Count == 0) return false;
        var last = plan.Legs[^1];
        var end = last.Points[^1];
        if (owner.PreciseEnd && !PathFollower.AtStandingPosition(end, owner.To, owner.Range)) return false;
        return !recovery || plan.Legs.Count > 1 || last.Kind is not (LegKind.Walk or LegKind.Fly)
            || !PathFollower.Near(here, end, Trip.EndArrive, last.Kind == LegKind.Fly);
    }

    internal static bool ReachesLatest(TripPlan plan, TripRequest latest)
    {
        if (latest.Floor != RouteFloor.Exact || plan.Failure != null || plan.Legs.Count == 0) return false;
        var last = plan.Legs[^1];
        if (last.Points.Count == 0) return false;
        var end = last.Points[^1];
        if (latest.PreciseEnd) return last.Kind == LegKind.Walk && PathFollower.AtStandingPosition(end, latest.To, latest.Range);
        return EndsInReach(last, end, latest);
    }

    /// <summary>
    /// A last leg that walks, or flies without landing, ends in reach of the goal. A walk: within the range across and the request's own
    /// allowance up or down (<see cref="TripRequest.Rise"/>). A flight that doesn't land: within the range in a straight line, as the
    /// planner takes it (at least <see cref="TripPlanner.Beside"/>).
    /// </summary>
    internal static bool EndsInReach(TripLeg last, Vector3 end, TripRequest latest) => last.Kind == LegKind.Walk
        ? Vector2.Distance(new Vector2(end.X, end.Z), new Vector2(latest.To.X, latest.To.Z)) <= latest.Range
          && TripPlanner.GetsThere(end, latest.To, latest.Range, latest.Rise)
        : last is { Kind: LegKind.Fly, Land: false } && Vector3.Distance(end, latest.To) <= MathF.Max(latest.Range, TripPlanner.Beside);

    internal void PlanningExpired(double now, RoutePlanWindow window)
    {
        if (Pathfinding)
        {
            // A first search's own tile wait makes a map failure only for a pursuit; an ordinary trip times out plainly.
            var mapReason = window.MapRetryReason ?? (Pursuing ? window.QueryMapReason : null);
            Stop(new NavFailure(mapReason ?? L("Working out the way there took too long."), Retryable: true,
                MapRequest: mapReason != null ? ActiveRequest : null), now);
        }
        // A re-aim that waited for tiles keeps that wait's map flag (UpdateMapWait), whatever kind of trip it is.
        else trip?.RetargetExpired(window.MapRetryReason ?? L("Working out the way there took too long."), window.MapRetryReason != null);
    }

    internal void UpdateMapWait(ref RoutePlanWindow window, string? reason)
    {
        window.QueryMapReason = reason;
        trip?.UpdateRetargetWait(reason, needsMap: reason != null);
    }

    internal RoutePlanStep CheckPlanWindow(ref RoutePlanWindow window, RouteCoverage coverage, double now, string? problem, int percent,
        out string? waitStatus)
    {
        waitStatus = null;
        var step = window.Decide(coverage, now);
        switch (step)
        {
            case RoutePlanStep.Plan:
                var missing = coverage == RouteCoverage.MissingTiles;
                UpdateMapWait(ref window, missing ? L("The map for the new destination is still being built.") : null);
                break;
            case RoutePlanStep.Wait:
                if (Pathfinding)
                    waitStatus = coverage == RouteCoverage.Unverified ? L("Checking the map for this route")
                        : L($"Waiting for the map for this route ({percent}%)");
                else UpdateMapWait(ref window, problem ?? L("The map for this route is still being checked."));
                break;
            case RoutePlanStep.Unavailable:
                Stop(new NavFailure(problem ?? L("The map for this zone is unavailable.")), now);
                break;
            case RoutePlanStep.MapExpired:
                var reason = problem ?? L("The map for this route is still being checked.");
                if (Pathfinding)
                    Stop(new NavFailure(reason, Retryable: true, MapRequest: ActiveRequest), now);
                else trip?.UpdateRetargetWait(reason, needsMap: true);
                break;
            case RoutePlanStep.TimedOut:
                PlanningExpired(now, window);
                break;
        }
        return step;
    }

    /// <summary>
    /// The link handed over (<see cref="DriverOrder.Take"/>) was taken, the character now at <paramref name="at"/>: see
    /// <see cref="Trip.LinkTaken"/>. Where the rest of its way is worth it (<see cref="TripTimeModel.RidesAgain"/>) and the game takes the
    /// mount right there (<paramref name="mayMount"/>), the trip mounts first and rides it: the way it has, handed to it again, so nothing
    /// is searched for and a refused mount leaves the walk. True when it does.
    /// </summary>
    public bool LinkTaken(double now, Vector3? at = null, bool mayMount = false)
    {
        if (trip is not { } t) return false;
        t.LinkTaken(now, at);
        // Waiting for a new way, or after a snag at a shortcut, it goes on as it is.
        if (!mayMount || t.Phase != TripPhase.Walk || t.HasOwnSnag || t.FollowingPreviousRoute || t.QueryPending
            || !TripTimeModel.RidesAgain(t.Legs, t.Leg, t.Departing(t.Request, at ?? t.Request.From, false, false, false))) return false;
        var rest = new TripPlan([.. t.Legs.Skip(t.Leg)], MountFirst: true, "", null) { EndSpot = t.ToEndSpot ? t.WayEnd : null };
        t.WaitForNewStart(now);
        t.Planned(rest, now);
        return t.Phase == TripPhase.Mount;
    }

    /// <summary>The link handed over couldn't be taken (<paramref name="bad"/>: its own failure, marked bad for the session by the caller): see <see cref="Trip.LinkFailed"/>.</summary>
    public void LinkFailed(string why, double now, bool bad = true, bool retryable = false, bool leftForPlayer = false)
    {
        if (leftForPlayer && trip is { Phase: TripPhase.Link }) playerWindowRequest = ActiveRequest;
        trip?.LinkFailed(why, now, bad, retryable);
    }

    /// <summary>Stops the trip going on. The last failure is kept (a stop is no failure of its own).</summary>
    public void Stop(NavFailure? why = null, double now = 0)
    {
        playerWindowRequest = null;
        if (trip is { Over: false }) End(why, now);
        if (why == null) finishedSnag = null;
        else Failure = why;
    }

    /// <summary>How the last trip ended, once (null when that was said already, or none has ended).</summary>
    public NavEnd? TakeEnd()
    {
        var e = ended;
        ended = null;
        return e;
    }

    private readonly List<string> endedLedges = new();

    /// <summary>The ended trips' ledge lines not yet said (<see cref="Trip.TakeLedgeLine"/>), once, oldest first; null when none is left.</summary>
    public string? TakeEndedLedge()
    {
        if (endedLedges.Count == 0) return null;
        var line = endedLedges[0];
        endedLedges.RemoveAt(0);
        return line;
    }

    /// <summary>
    /// The last trip's estimated and real times (<see cref="Move.Trip.TimesLine"/>), once, for the debug log: every trip
    /// that ends has them, arrived, failed, stopped or replaced by a new one. Null when said already.
    /// </summary>
    public string? TakeTimes()
    {
        var times = endedTimes;
        endedTimes = null;
        return times;
    }

    /// <summary>
    /// For the debug log, once per ended trip: the measured values and speeds its plans used, and what each of its samples did
    /// to them (blended in when the trip ended). Null when said already, or when there is no store of measured values or speeds.
    /// </summary>
    public string? TakeMeasured()
    {
        var said = endedMeasures;
        endedMeasures = null;
        return said;
    }

    /// <summary>
    /// A trip has ended: its times for the log, its samples into the measured values and its steady stretches into the speed book
    /// (the values and speeds it used are said first).
    /// </summary>
    private void Ended(Trip t, double now, bool allowRestart = true)
    {
        // Only a real snag contributes a timestamp. A stop or replacement
        // cannot give a borrowed block another minute.
        if (t.ShortcutSnagAt is { } at && character != 0 && territory != 0)
        {
            if (allowRestart) finishedSnag = (t.Request, at, now);
            shortcutSnags.RemoveAll(previous => !RecentSnag(previous.At, at)
                || previous.Character == character && previous.Zone == territory);
            shortcutSnags.Add((character, territory, at));
        }
        // Its ledge lines not yet said (a trip replaced or stopped mid-jump says how the jump ended there): said with the trip's end.
        while (t.TakeLedgeLine() is { } ledge) endedLedges.Add(ledge);
        endedTimes = t.TimesLine;
        asides = t.Asides;
        if (t.RefusedLanding is { } spot)
        {
            refused = (spot, t.RefusedAgain, t.Request.To, territory, double.IsNaN(lastNow) ? 0 : lastNow);
            refusals?.Add(territory, spot, unixSeconds());
            if (t.RefusedAgain is { } again) refusals?.Add(territory, again, unixSeconds());
        }
        var parts = new List<string>();
        if (measures != null) parts.Add($"measured values used: {measures.Line()}; this trip's samples: {measures.Record(t.Samples)}");
        if (speeds != null) parts.Add($"speeds used: {speeds.Line(character, territory)}; this trip's speed samples: {speeds.Record(character, territory, t.SpeedSamples)}");
        endedMeasures = parts.Count == 0 ? null : string.Join("; ", parts);
    }

    public DriverOrder Tick(NavWorld w)
    {
        lastNow = w.Character.Time;
        var before = trip;
        var phase = before?.Phase;
        var order = Advance(w);
        if (w.Territory != territory || !w.Present) finishedSnag = null;
        learning?.Observe(before, phase, w, order);
        return order;
    }

    private DriverOrder Advance(NavWorld w)
    {
        var s = w.Character;
        var moved = lastPosition is { } last && Vector3.Distance(last, s.Position) >= Moved;
        lastPosition = s.Position;
        if (trip is not { Over: false } t)
        {
            if (trip is { Over: true }) Finish(s.Time, s.Position);
            return DriverOrder.Off;
        }

        // A link's own loading screen and scene are part of taking it (the zone stays the same).
        var linking = t.Phase == TripPhase.Link;
        var stop = w.HookFault ? new NavFailure(L("Provenance's movement stopped after an error in the game's input (the log has it)."))
            : !w.Present ? new NavFailure(L("The character isn't there any more."), Retryable: true)
            : linking && w.Territory != territory && !w.Loading ? new NavFailure(L("The zone changed."), Retryable: true)
            : !linking && (w.Loading || w.Territory != territory) ? new NavFailure(L("The zone changed."), Retryable: true)
            : !linking && w.Cutscene ? new NavFailure(L("A cutscene started."), Retryable: true)
            : w.KnockedOut ? new NavFailure(L("The character was knocked out."))
            : w.Refusal
              ?? (w.Input == InputSeen.Player ? new NavFailure(L("You moved the character yourself, so the trip stopped."), ByPlayer: true)
                  : w.Input == InputSeen.Other ? new NavFailure(L("Stopped: another plugin is steering the character at the same time."), SteeringRequest: requestNumber)
                  : null);
        if (stop != null)
        {
            End(stop, s.Time);
            return DriverOrder.Off;
        }

        // Talking to someone or casting: the trip waits, its clocks with it (a link's talk is the link's own).
        if ((w.Talking || w.Casting) && !linking)
        {
            if (double.IsNaN(busySince)) busySince = s.Time;
            if (s.Time - busySince > BusyLimit.TotalSeconds)
            {
                var reason = w.Talking
                    ? L("The character stayed busy talking to someone; the trip stopped.")
                    : L("The trip stopped because the character was still casting after a minute.");
                End(new NavFailure(reason, Retryable: true), s.Time);
                return DriverOrder.Off;
            }
            t.Wait(s, talking: w.Talking);
            return new DriverOrder(hooks, false, 0, 0, TripPress.None, null, false);
        }
        busySince = double.NaN;

        var order = t.Tick(s with { MayLearn = s.MayLearn && w.InjectedLastFrame });
        if (t.Over)
        {
            Finish(s.Time, s.Position);
            return DriverOrder.Off with { Rejected = order.Rejected, ObservedCrossingFailure = order.ObservedCrossingFailure };
        }
        var plan = order.Replan ? t.Departing(t.Request, s.Position, s.Mounted, s.Flying, s.Diving) : null;
        // Watch for manual input even while the first flight turn holds the mount in place.
        hooks |= order.Move || t.Phase == TripPhase.Cruise;
        return new DriverOrder(hooks, hooks && order.Move, order.Heading, order.Pitch, order.Press, plan, w.InjectedLastFrame && moved,
            order.Take, order.Rejected, order.ObservedCrossingFailure, order.Creep, order.Lift);
    }

    private void Arrived(Trip t, Vector3? at, double now)
    {
        ended = new NavEnd(true, null, t.ShortBy, t.Asides);
        if (t.ShortBy > 0 && at is { } end)
            Short = new NavShort(t.Request.To, end, t.ShortBy, now, t.Request.MayFly, t.Request.Links);
    }

    /// <summary>The trip is over by itself (arrived, or failed on its own): said once, the hooks off.</summary>
    private void Finish(double now, Vector3 at)
    {
        if (trip == null) return;
        var t = trip;
        trip = null;
        hooks = false;
        Ended(t, now);
        if (t.AtAnEdge) edgeStop = (at, territory);
        else if (!AtEdgeStop(at, territory)) edgeStop = null;
        if (t.Phase == TripPhase.Done) Arrived(t, at, now);
        else
        {
            Failure = new NavFailure(t.Failure ?? L("Stopped."), t.FailureRetryable, MapRequest: t.FailureNeedsMap ? requestNumber : null,
                MapAnswer: t.FailureMapAnswer, SteppedAside: t.SteppedAside, NoHeadway: t.NoHeadway, LandingRefused: t.LandingRefused,
                TakeOffRefused: t.TakeOffRefused) { FlightOnlyRefusal = t.FlightOnlyRefusal, AtAnEdge = t.AtAnEdge, GoalOffGround = t.GoalOffGround, LinkFailed = t.FailedAtLink };
            ended = new NavEnd(false, Failure, Asides: t.Asides);
        }
    }

    /// <summary>Ends the trip going on (with a reason, or none for a plain stop or a new trip, <paramref name="how"/>).</summary>
    private void End(NavFailure? why, double now, TripEnd how = TripEnd.Stopped)
    {
        hooks = false;
        if (trip == null) return;
        var t = trip;
        trip = null;
        if (!t.Over) t.Stop(why?.Text ?? L("Stopped."), how);
        Ended(t, now, allowRestart: why != null && !why.ByPlayer);
        if (why != null)
        {
            Failure = why;
            ended = new NavEnd(false, why, Asides: t.Asides);
        }
        else if (t.Phase == TripPhase.Done) Arrived(t, lastPosition, now);
    }
}
