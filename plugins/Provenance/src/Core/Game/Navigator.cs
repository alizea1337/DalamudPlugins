using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Game.Nav;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game;

/// <summary>
/// What finds paths and moves the character on Provenance's trips: Provenance's own navigation (<see cref="OwnNavigator"/>).
/// A trip it can't do fails with its reason (<see cref="Failure"/>). Reading it never changes anything. Before the plugin has
/// set it up, and after it unloads, nothing moves and nothing is busy.
/// </summary>
internal static class Navigator
{
    private static OwnNavigator? own;

    /// <summary>Plugin.cs, on load.</summary>
    public static void Set(OwnNavigator navigator) => own = navigator;

    /// <summary>Plugin.cs, on unload.</summary>
    public static void Forget() => own = null;

    /// <summary>For messages: "Provenance's navigation".</summary>
    public static string Name => own?.Name ?? L("Provenance's navigation");
    /// <summary>For messages: "Provenance's map".</summary>
    public static string MapName => own?.MapName ?? L("Provenance's map");

    /// <summary>
    /// For a run's start check: why no run that moves the character can start (the game's movement wasn't found, after a game
    /// update), with what to do, or null.
    /// </summary>
    public static string? CantMove => own?.CantMove;

    public static bool Ready => own?.Ready ?? false;
    public static string? ReadinessProblem => own?.ReadinessProblem;
    public static float BuildProgress => own?.BuildProgress ?? -1f;

    /// <summary>True while a path is being computed or walked.</summary>
    public static bool Busy => own?.Busy ?? false;

    /// <summary>The movement request currently running.</summary>
    public static ulong? ActiveRequest => own?.ActiveRequest;

    /// <summary>The request has interacted with a transport holder and is still taking that link.</summary>
    public static LinkEventState LinkEventFor(ulong? request)
        => request is { } id && own != null ? own.LinkEventFor(id) : LinkEventState.None;

    /// <summary>The link owns this request's idle wait.</summary>
    public static bool AtLinkFor(ulong? request, bool moved) => request is { } id && own != null && own.AtLinkFor(id, moved);

    /// <summary>True while a path is still being worked out: the character stands still meanwhile (a long flight can take several seconds).</summary>
    public static bool Pathfinding => own?.Pathfinding ?? false;
    /// <summary>What the trip waits for while its way is worked out, for the status line.</summary>
    public static string? RouteMapStatus => own?.RouteMapStatus ?? own?.FlightMapStatus;
    public static bool WaitingForRouteMap => own?.RouteMapStatus != null;
    public static Vector3? ResolvedFloor => own?.ResolvedFloor;
    public static Vector3? CoveredFloor(Vector3 guess, bool knownHeight, bool mayFly, LinkRules rules)
        => own?.CoveredFloor(guess, knownHeight, mayFly, rules);

    /// <summary>The trip is bringing the character down: a flight that lands lies ahead or is under way (<see cref="Trip.Landing"/>).</summary>
    public static bool Landing => own?.Landing ?? false;
    public static bool HoldForTransfer(bool moved) => own?.HoldForTransfer(moved) ?? false;

    /// <summary>
    /// The trip moving the character for <paramref name="request"/> walks or flies along its way with nothing under way that has to finish
    /// first: a new goal can be handed to it without stopping (<see cref="MoveCloseTo"/>'s <c>redirect</c>).
    /// </summary>
    public static bool CanRedirect(ulong? request) => request is { } id && own != null && own.CanRedirect(id);

    /// <summary>
    /// The trip is walking to the varied spot it ends at, inside its caller's range (<see cref="Trip.ToEndSpot"/>): the caller lets
    /// it get there before judging whether it has arrived.
    /// </summary>
    public static bool ToEndSpot => own?.ToEndSpot ?? false;

    /// <param name="mayMount">It may mount up on its own.</param>
    /// <param name="rules">The links it never takes (<see cref="TripRequest.Links"/>).</param>
    /// <param name="misses">The ledges missed so far for the goal the caller goes on asking for; null: as <see cref="TripDriver.Go"/> says.</param>
    public static bool MoveTo(Vector3 destination, bool fly, bool mayMount = true, RouteFloor floor = RouteFloor.Exact, LinkRules rules = default,
        TripMisses? misses = null)
    {
        AskToStand();
        return own?.MoveTo(destination, fly, rules, mayMount, floor, misses) ?? false;
    }

    /// <summary>
    /// A trip from a seat: the character is asked to stand up first (the activities wait meanwhile). The trip isn't refused for
    /// it, so no caller takes a seat for a failed walk.
    /// </summary>
    private static void AskToStand() => Seat.StandFirst("a trip");

    /// <summary>The map flag in this zone; null without one here (<see cref="Flag"/> tells whether one is elsewhere).</summary>
    public static Vector3? FlagPoint => own?.FlagPoint;

    /// <summary>The map flag, in whatever zone.</summary>
    public static (uint Zone, Vector2 At)? Flag => own?.Flag;

    /// <summary>The floors over each other at a spot of this zone; empty while its map isn't there.</summary>
    public static IReadOnlyList<float> FloorsAt(Vector2 at) => own?.FloorsAt(at) ?? [];

    /// <summary>Walks until within <paramref name="range"/> of the destination.</summary>
    /// <param name="variedWithin">
    /// The caller's own range (its reach to talk or gather, wider than <paramref name="range"/>), when the trip may end anywhere inside
    /// it (an NPC, a vendor, an ordinary node): the trip then ends at a varied spot on the side it arrives from, inside it; 0: the end
    /// is as asked.
    /// </param>
    /// <param name="exactLanding">
    /// A flight comes down on the first landing that works (a landing the player saved): otherwise one better left gives way to another
    /// near it (<see cref="TripRequest.ExactLanding"/>).
    /// </param>
    /// <param name="rideFollows">The caller mounts up straight after this walk: Sprint isn't pressed on it (<see cref="TripRequest.RideFollows"/>).</param>
    /// <param name="rise">How far above or below the destination the trip counts as there (<see cref="TripRequest.Rise"/>); 0: the usual.</param>
    /// <param name="landOnGoal">A flight lands on the destination itself (<see cref="TripRequest.LandOnGoal"/>).</param>
    /// <param name="landIn">A flight lands anywhere in this area (<see cref="TripRequest.LandIn"/>).</param>
    /// <param name="continuing">The active request when Travel follows the same moving target.</param>
    /// <param name="targetMoved">Travel saw the target itself move (not a marker found, not a walk-out spot): the trip is a pursuit.</param>
    /// <param name="redirect">The caller's goal changed for another while moving: the trip under way takes it without stopping (<see cref="CanRedirect"/>).</param>
    /// <param name="knownHeight">The destination's height is its own, not a guess (<see cref="TripRequest.KnownHeight"/>).</param>
    /// <param name="misses">As for <see cref="MoveTo"/>.</param>
    public static bool MoveCloseTo(Vector3 destination, bool fly, float range, bool mayMount = true, bool preciseEnd = false,
        double? mapWaitSeconds = null, RouteFloor floor = RouteFloor.Exact, float variedWithin = 0, bool exactLanding = false, bool rideFollows = false,
        float rise = 0, bool landOnGoal = false, LandingArea? landIn = null, ulong? continuing = null, bool targetMoved = false, bool redirect = false,
        LinkRules rules = default, bool knownHeight = false, TripMisses? misses = null)
    {
        AskToStand();
        return own?.MoveCloseTo(destination, fly, range, rules, mayMount, preciseEnd, mapWaitSeconds, floor, variedWithin, exactLanding, rideFollows, rise,
            landOnGoal, landIn, continuing, targetMoved, redirect, knownHeight, misses) ?? false;
    }

    /// <summary>An open alternative with a short dry walk back to the stand.</summary>
    public static Vector3? OpenGroundNear(Vector3 stand, Vector3? below = null) => own?.OpenGroundNear(stand, below);

    /// <summary>Closest point on the walkable map to a spot.</summary>
    public static Vector3? NearestPoint(Vector3 near, float halfXz, float halfY) => own?.NearestPoint(near, halfXz, halfY);

    /// <summary>
    /// Where a walk from the character to a spot close by ends, searched at once: null when none leads there. Not ready while the map
    /// of the ground between can't be asked.
    /// </summary>
    public static (bool Ready, Vector3? End) WalkEnd(Vector3 to) => own?.WalkEnd(to) ?? (false, null);

    public static void Stop() => own?.Stop();

    /// <summary>
    /// Direct drive, for a caller that times its own steps (a jump puzzle): steers along <paramref name="heading"/> this frame and the
    /// next, walking or running, while no trip runs. Ask again every frame; an ask not repeated is let go by itself within a frame
    /// or two (<see cref="OwnNavigator.Drive"/>). False when it can't steer (a trip runs, the movement is missing, or the player's own
    /// movement took over): the caller stops and calls <see cref="Release"/>.
    /// </summary>
    /// <param name="move">False holds the drive without moving (between steps), so the player's own input is still noticed.</param>
    public static bool Drive(float heading, bool walk, bool move = true) => own?.Drive(heading, walk, move) ?? false;

    /// <summary>Why the direct drive stopped by itself, for the caller's message (<see cref="DriveStop.Unavailable"/> without a navigator).</summary>
    public static DriveStop DriveStopped => own?.DriveStopped ?? DriveStop.Unavailable;

    /// <summary>Turns the standing character to face a heading on the spot, for a direct-drive caller: only after this frame's <see cref="Drive"/> succeeded.</summary>
    public static bool Face(float heading) => own?.Face(heading) ?? false;

    /// <summary>Lets go of a direct drive at once; call it on every way out of the caller's steps.</summary>
    public static void Release() => own?.ReleaseDrive();

    /// <summary>Presses Jump for a direct-drive caller (only after this frame's <see cref="Drive"/> succeeded), when the game says it can be used now.</summary>
    public static bool Jump() => own?.PressJump() ?? false;

    /// <summary>The walking path (no flying) between two points, worked out in the background; null when it can't be asked.</summary>
    public static Task<List<Vector3>>? GroundPath(Vector3 from, Vector3 to) => own?.GroundPath(from, to);

    /// <summary>
    /// Why the last trip ended without arriving, kept until the next trip starts: whether it passes (try again), was the player's
    /// doing, or is a real "can't get there".
    /// </summary>
    public static NavFailure? Failure => own?.Failure;

    /// <summary>
    /// The last trip ended as close as the map gets to its goal, which is out of reach, kept until the next trip starts: asking
    /// again from there starts nothing new for a moment.
    /// </summary>
    public static NavShort? Short => own?.Short;

    /// <summary>Where the shipped links put a town's aetheryte or aethernet shard; null when they don't have it. Framework thread.</summary>
    public static Vector3? CrystalPlace(uint aetheryteId) => own?.CrystalPlace(aetheryteId);

    /// <summary>
    /// For the teleport choice: the planned seconds from each of <paramref name="froms"/> to <paramref name="goal"/> in <paramref name="zone"/>,
    /// on the zone's live map or its saved one (<see cref="ZoneTravelTimes"/>), worked out on the thread pool; null for all when there is
    /// no map to plan on.
    /// </summary>
    public static Task<IReadOnlyList<float?>?>? TravelTimes(uint zone, Vector3 goal, float range, IReadOnlyList<Vector3> froms, bool mayFly,
        CancellationToken cancel, LinkRules rules, bool mayMount = true, TripTimeModel? times = null)
        => own?.TravelTimes(zone, goal, range, froms, mayFly, cancel, rules, mayMount, times);

    /// <summary>The next stop is in that zone: its saved map is loaded now, so the trip there doesn't wait for it (<see cref="ZoneTravelTimes.LoadAhead"/>).</summary>
    public static void LoadAhead(uint zone) => own?.LoadAhead(zone);

    /// <summary>False while comparing the remaining stops. A missing order preserves the caller's priorities.</summary>
    public static bool TryNodeOrder(ref NodeTourAsk? pending, Vector3 start, Vector3[] points, float range, out int[]? order)
    {
        order = null;
        if (points.Length is >= 2 and <= NodeTour.ExactLimit)
        {
            pending ??= own?.NodeTimes(start, points, range);
            if (pending != null && !pending.TryOrder(System.DateTime.UtcNow, start, points, out order)) return false;
        }
        pending?.Cancel();
        pending = null;
        return true;
    }

    /// <summary>The time model for trips in a zone (the values measured on this PC and the zone's speeds).</summary>
    public static TripTimeModel TimesIn(uint zone) => own?.TimesIn(zone) ?? TripTimeModel.Starting;

    /// <summary>The time model a trip asked now in a zone is planned with (Sprint, Jog).</summary>
    public static TripTimeModel TripTimesIn(uint zone) => own?.TripTimesIn(zone) ?? TripTimeModel.Starting;
}

/// <summary>Why a direct drive stopped by itself (<see cref="Navigator.DriveStopped"/>).</summary>
internal enum DriveStop
{
    None,
    /// <summary>The player's own movement, turning or jumping.</summary>
    Player,
    /// <summary>Movement input from something else (another plugin).</summary>
    Other,
    /// <summary>One of the navigator's own trips runs or took over.</summary>
    Trip,
    /// <summary>Something stopped the navigator from outside (a stop command, another run).</summary>
    Stopped,
    /// <summary>The caller missed a frame (or more): its timing is stale.</summary>
    Lapsed,
    /// <summary>The movement override failed.</summary>
    Fault,
    /// <summary>The movement hooks are missing.</summary>
    Unavailable,
}
