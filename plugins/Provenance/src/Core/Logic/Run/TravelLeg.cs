using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Run;

internal enum TravelMapStep { Continue, Wait, UpdateGoal, Retry, Fail }

/// <summary>Travel's part of a navigation request, including the goal it is following and the floor it has chosen.</summary>
internal sealed class TravelLeg(ulong? request = null)
{
    public static readonly TimeSpan ReissueEvery = TimeSpan.FromSeconds(0.25);
    public ulong? Request { get; private set; } = request;
    private Vector3? ground;
    private Vector3? followedGoal;
    private RouteFloor floor;
    private int mapExpiries;
    private (Vector3 From, DateTime Since)? movementIdle;
    private (Vector3 From, DateTime Since)? retryIdle;

    /// <summary>A crossing has already taken us past the source crystal. Same-zone shortcuts still need their shard.</summary>
    public static bool SkipCrystal(uint here, uint crystal, uint destination) => here == destination && crystal != destination;

    public void ResetIdle() => movementIdle = retryIdle = null;

    public static (DateTime Step, DateTime Walk) ResumeDeadlines(DateTime step, DateTime walk, bool arriving,
        DateTime start, DateTime now)
    {
        var delay = now > start ? now - start : TimeSpan.Zero;
        return (!arriving && step > start ? step + delay : step, walk > start ? walk + delay : walk);
    }

    private void BeginPlanning()
    {
        // Keep the reissue allowance if this query fails. Steering gets a fresh allowance when a route is accepted.
        retryIdle ??= movementIdle;
        movementIdle = null;
    }

    public void ObserveRoute(ulong? active, bool waiting, bool planning, Vector3 me, DateTime now)
    {
        if (!Owns(active)) return;
        if (waiting) ResetIdle();
        else if (planning)
        {
            BeginPlanning();
            retryIdle ??= (me, now);
        }
        else
        {
            retryIdle = null;
            movementIdle ??= (me, now);
        }
    }

    public bool Stalled(Vector3 me, DateTime now, TimeSpan allowance, out TimeSpan elapsed)
    {
        ref var clock = ref (movementIdle.HasValue ? ref movementIdle : ref retryIdle);
        if (clock is not { } idle || Vector3.Distance(idle.From, me) > 2f) clock = (me, now);
        elapsed = now - clock.Value.Since;
        return elapsed > allowance;
    }

    public void Issued(ulong? id, Vector3? following, RouteFloor requestedFloor, bool planning = false)
    {
        if (planning) BeginPlanning();
        Request = id;
        ground = null;
        followedGoal = following;
        floor = requestedFloor;
    }

    /// <summary>
    /// The goal changed for another while the request keeps moving (a quest's target came into view on the way to its marker): what this
    /// leg learned about the old goal (its floor, its height, the goal it followed) is dropped; the request stays this leg's, so the next
    /// walk re-aims it instead of starting another.
    /// </summary>
    public void Redirected()
    {
        ground = null;
        followedGoal = null;
        floor = RouteFloor.Exact;
    }

    public bool Owns(ulong? id) => Request.HasValue && Request == id;

    public bool FollowsMarker(ulong? active) => Owns(active) && floor == RouteFloor.Nearby;

    /// <summary>Only a ground refusal of the goal counts, never a flight, separate landing or walk to open sky.</summary>
    public NavFailure? DestinationRefusal(NavFailure failure, bool exactLanding)
        => followedGoal.HasValue && !exactLanding && failure.GroundRefusal ? failure : null;

    /// <summary>Keep the original height hint apart from any walkable floor the planner later finds.</summary>
    public Vector3 MarkerHint(ulong? active, Vector3 guess)
        => FollowsMarker(active) && followedGoal is { } sent ? guess with { Y = sent.Y } : guess;

    public bool GoalMoved(Vector3 sent, Vector3 goal, RouteFloor targetFloor, float tolerance)
    {
        if (floor == RouteFloor.Nearby && targetFloor == RouteFloor.Nearby && ground == null) goal.Y = sent.Y;
        return Vector3.DistanceSquared(sent, goal) > tolerance * tolerance;
    }

    public TravelMapStep MapStep(ulong? activeRequest, bool waiting, bool planning, ulong? expiredRequest,
        Vector3 goal, RouteFloor targetFloor, TimeSpan sinceIssue)
    {
        if (Owns(activeRequest))
        {
            if (waiting && sinceIssue < ReissueEvery) return TravelMapStep.Wait;
            if ((waiting || planning) && followedGoal is { } sent)
            {
                var moved = GoalMoved(sent, goal, targetFloor, waiting ? 1 : 3);
                if (moved || targetFloor != floor) return TravelMapStep.UpdateGoal;
            }
            if (waiting) return TravelMapStep.Wait;
            if (!planning) mapExpiries = 0;
        }
        else if (Owns(expiredRequest))
        {
            ResetIdle();
            Request = null;
            return ++mapExpiries <= 2 ? TravelMapStep.Retry : TravelMapStep.Fail;
        }
        return TravelMapStep.Continue;
    }

    // The ground joined to the character can change after takeoff. Keep the chosen floor for this trip
    // and sample again after it ends, is replaced, or has to recover.
    public Vector3? GroundFor(ulong? activeRequest, Vector3? resolved = null)
    {
        if (!Owns(activeRequest)) return null;
        if (floor == RouteFloor.Nearby) ground ??= resolved;
        return ground;
    }

    /// <summary>A floor checked for this marker, or the original guess once an accepted partial route can actually be followed.</summary>
    public Vector3? MarkerArrival(ulong? activeRequest, bool planning, bool completed, Vector3 guess, Vector3? coveredFloor)
    {
        if (coveredFloor.HasValue) return coveredFloor;
        if (floor != RouteFloor.Nearby || !Request.HasValue) return null;
        return (Owns(activeRequest) && !planning || completed) ? ground ?? followedGoal ?? guess : null;
    }

    /// <summary>
    /// A target in view, or an open spot to walk out of a building to (set only while walking out), is planned to exactly.
    /// Otherwise the goal is a position from a table or a marker, often with a guessed height (the character's own when none is
    /// given), so the plan goes to the floor near it, whether or not the walk starts under a roof.
    /// </summary>
    public static RouteFloor FloorFor(bool targetSeen, bool walkingOutToSpot)
        => targetSeen || walkingOutToSpot ? RouteFloor.Exact : RouteFloor.Nearby;

    public static bool WaitForLaunchWalk(bool busy, DateTime started, DateTime now)
        => busy && now - started < TimeSpan.FromSeconds(6);

    public static bool CheckFromBelow(Vector3 me, Vector3 target, float maxRise, NavFailure? failure)
        => failure is null or { MapAnswer: true, ByPlayer: false, Retryable: false }
            && target.Y - me.Y > maxRise && Vector3.DistanceSquared(me, target) <= 25f;

    /// <summary>How far off an NPC or object the wider walk may end (yalms): the game takes a talk from up to about six.</summary>
    public const float TalkReach = 5.5f;

    /// <summary>
    /// The map has no ground near the NPC or object the walk goes to (it stands on a stage, behind a deep counter): the walk is asked for once
    /// more with <see cref="TalkReach"/>, where the planner aims at ground round the target, before the trip pays for a teleport or gives up.
    /// </summary>
    /// <param name="asked">The range the failed walk was asked for: the wider one isn't asked for again.</param>
    /// <param name="talkTarget">An NPC or object is in view at the goal, so the game can say whether it is in reach from where the walk ends.</param>
    public static bool AskWider(NavFailure failure, float asked, bool talkTarget)
        => failure is { MapAnswer: true, GoalOffGround: true, ByPlayer: false, Retryable: false } && talkTarget && asked < TalkReach;

    public static bool NeedsDescent(bool inFlight, bool diving, bool ownLanding, bool approachingCover,
        float flat, float range, float rise, float maxRise)
        => inFlight && !diving && !ownLanding && !approachingCover && flat <= range + 2f && rise > maxRise;

    /// <summary>Arriving at a spot whose height is known (and isn't in view yet): this far above or below it at most, or the trip's own reach when wider.</summary>
    public const float SpotRise = 10f;

    /// <summary>
    /// How far above or below the target the character may stand and be there: <paramref name="seenRise"/> for a target in view, the spot's own
    /// allowance until then (at the foot of its cliff, or on the floor below, the trip isn't there yet and goes on up or round), and no limit
    /// (null) on a quest mount that is kept, whose action reaches up and down.
    /// </summary>
    public static float? ArrivalRise(bool keepMount, bool seen, float seenRise, float range)
        => keepMount ? null : seen ? seenRise : Math.Max(SpotRise, range);

    public static bool InArrivalRange(Vector3 me, Vector3 target, float range, float? maxRise)
        => Vector2.DistanceSquared(new(me.X, me.Z), new(target.X, target.Z)) <= range * range
            && (maxRise == null || Math.Abs(me.Y - target.Y) <= maxRise);

    /// <summary>
    /// Travel has arrived: within its range of the target, unless Provenance's own trip is still walking to the varied spot it ends at
    /// (<paramref name="toEndSpot"/>). That spot lies inside the range, so the edge of the range would always come first and the trip
    /// would never get there; once it has, the game is asked whether the character can interact from where it stands.
    /// </summary>
    public static bool Arrives(Vector3 me, Vector3 target, float range, float? maxRise, bool toEndSpot)
        => !toEndSpot && InArrivalRange(me, target, range, maxRise);

    /// <summary>
    /// Whether being near enough may count as arrived yet. A trip that has to come down first (<paramref name="downFirst"/>: the one before
    /// it ended hovering over a landing the game refused) isn't there in the air until it was given a way, which brings it down elsewhere.
    /// </summary>
    public static bool MayArrive(bool downFirst, bool inFlight, bool hasAWay) => !downFirst || !inFlight || hasAWay;

    /// <summary>
    /// A trip that may come down anywhere in an area (<see cref="TripRequest.LandIn"/>) has arrived once the character is down inside it,
    /// however far from the target itself: a walk on to the target could lead off the rock it landed on. Asked before the distance is.
    /// </summary>
    /// <param name="ownLanding">The trip is still setting the character down: it says itself when that is done.</param>
    public static bool ArrivesIn(LandingArea area, Vector3 me, bool inFlight, bool ownLanding)
        => !inFlight && !ownLanding && area.Holds(me);

    /// <summary>
    /// A flight of Provenance's own navigation lands on the first spot that works, not on one drawn among several
    /// (<see cref="TripRequest.ExactLanding"/>), when the trip heads for a spot to land on: one of its own
    /// (<paramref name="ownSpot"/>: a landing the player saved, or the spot the caller lands at, such as a tribe's quest giver's), or the
    /// open spot outside a building (<paramref name="openSpot"/>).
    /// </summary>
    public static bool LandsExactly(bool ownSpot, bool openSpot) => ownSpot || openSpot;
}
