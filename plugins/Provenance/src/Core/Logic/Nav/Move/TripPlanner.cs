using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>What a trip is planned from: the maps' answers, as <see cref="NavMaps"/> gives them (see <see cref="NavTripMaps"/>).</summary>
public interface ITripMaps
{
    /// <summary>A path on the ground (waits a bounded time for its tiles).</summary>
    Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel);

    /// <summary>
    /// A path on the ground as <see cref="Walk"/> finds it, searched keeping away from <paramref name="avoid"/> (a trip's first way: steps
    /// near it cost more, <see cref="AvoidLine"/>), so a second way round an obstacle comes back where there is one. Its routing cost is
    /// the walk's own (the line's cost only steers the search). Null when the map can't search that way (no second way on the ground then).
    /// </summary>
    Task<NavAnswer<GroundPath?>> WalkAvoiding(Vector3 from, Vector3 to, IReadOnlyList<Vector3> avoid, CancellationToken cancel)
        => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, null));

    /// <summary>A connected floor for landing and ledge checks. Includes verified walk-overs.</summary>
    Task<NavAnswer<GroundPath?>> WalkOnFloor(Vector3 from, Vector3 to, CancellationToken cancel) => Walk(from, to, cancel);

    /// <summary>The landing check begins (for the plan's times in the debug log); it ends when the answer is disposed. Null: not timed.</summary>
    IDisposable? CheckingLanding() => null;

    /// <summary>Waits a bounded time for the flight map: Ready, or why there is none (NotReady when the wait ran out).</summary>
    Task<NavStatus> FlightReady(CancellationToken cancel);

    /// <summary>The flight map is there now, without a wait (<see cref="FlightReady"/>). False where that can't be told: the ground is asked first then.</summary>
    bool FlightNow => false;

    /// <summary>The free space nearest a point (the flight map must be ready).</summary>
    Vector3? Lift(Vector3 point, AirMode mode);

    /// <summary>The free space nearest a point that a flight from <paramref name="from"/> can reach.</summary>
    Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from);

    /// <summary>The waterline paired with this free point, if the map permits crossing it.</summary>
    Vector3? DiveSurface(Vector3 free) => null;

    /// <summary>A flight between two free points.</summary>
    AirPath Fly(Vector3 from, Vector3 to, AirMode mode);

    /// <summary>
    /// A flight between two free points that stops when <paramref name="cancel"/> is cancelled (no path then): for an extra search whose
    /// time ran out, so it doesn't keep a core busy for nothing. A map whose flight search can't stop early answers as <see cref="Fly"/>.
    /// </summary>
    AirPath Fly(Vector3 from, Vector3 to, AirMode mode, CancellationToken cancel) => Fly(from, to, mode);

    /// <summary>
    /// The height of walkable ground straight below a free point, when the free space reaches down to it (nothing
    /// solid between) within <paramref name="depth"/>; null otherwise.
    /// </summary>
    NavAnswer<float?> GroundUnder(Vector3 point, float depth);

    /// <summary>
    /// The floor the flight map itself has under a free point (a rock, a roof or an awning the ground map has no ground on), which may
    /// really lie a little to the side; null where it has none, where the ground map has the top of water there, or without a flight map.
    /// </summary>
    float? SolidUnder(Vector3 free) => null;

    /// <summary>The two maps' heights for the top of one water differ by at most this much, in yalms.</summary>
    protected const float WaterTop = 1f;

    /// <summary>Whether the ground at a point is marked "no landing" by the game's own material; false where that can't be told.</summary>
    bool NoLanding(Vector3 point) => false;

    /// <summary>
    /// Whether the ground at a point is a small island of its own (a roof, a ledge, the top of a crate: fewer polygons
    /// joined on foot than a closed pocket has); null when that can't be told yet.
    /// </summary>
    bool? SmallIsland(Vector3 point);

    /// <summary>Also rule out broad islands when the map knows their extent.</summary>
    bool? SmallIsland(Vector3 point, float maxSpan) => SmallIsland(point);

    bool QuestGateAhead(Vector3 from, Vector3 to) => false;

    /// <summary>Whether this exact segment can be walked on the intended floor while respecting the route's obstacles.</summary>
    bool GroundTurnClear(Vector3 from, Vector3 to) => false;

    /// <summary>Height reached on the same ground at the target X/Z. A search hint only, without obstacle checks.</summary>
    float? WalkHeight(Vector3 from, Vector3 to) => null;

    /// <summary>Whether this exact segment stays in free space in the same flight or diving medium.</summary>
    bool AirTurnClear(Vector3 from, Vector3 to) => false;

    /// <summary>
    /// Whether a flight found may take this straight line instead of its corners there: in free air as <see cref="AirTurnClear"/> says.
    /// False where the map can't tell, which leaves the line as found (<see cref="AirLine.Straighten"/>). Every
    /// real map answers both alike; it is asked apart so that a made-up one can have free air and still fly the corners it was given.
    /// </summary>
    bool AirShortcutClear(Vector3 from, Vector3 to) => false;

    /// <summary>
    /// Whether a whole line of corners can be walked, each piece as <see cref="GroundTurnClear"/> answers it (every changed
    /// piece of a route is asked here before it is used).
    /// </summary>
    bool GroundPathClear(IReadOnlyList<Vector3> points)
    {
        if (points.Count < 2) return false;
        for (var i = 1; i < points.Count; i++)
            if (!GroundTurnClear(points[i - 1], points[i])) return false;
        return true;
    }

    /// <summary>
    /// Whether a whole line of flight corners stays in free space, each piece as <see cref="AirTurnClear"/> answers it (every
    /// changed piece of a flight is asked here before it is used).
    /// </summary>
    bool AirPathClear(IReadOnlyList<Vector3> points)
    {
        if (points.Count < 2) return false;
        for (var i = 1; i < points.Count; i++)
            if (!AirTurnClear(points[i - 1], points[i])) return false;
        return true;
    }

    /// <summary>
    /// The ground at a point and how far, across, the nearest wall is from it, up to <paramref name="reach"/>
    /// (<see cref="GroundMap.WallDistance"/>). The "wall" is the edge of walkable ground on the map, which keeps
    /// <see cref="GroundSettings.AgentRadius"/> off the real wall. Null while the map can't tell (nothing then moves).
    /// </summary>
    WallRoom? WallDistance(Vector3 point, float reach) => null;

    /// <summary>
    /// How much room a stretch has to either side, by sideways probes along it, to the edge of walkable ground, up to
    /// <paramref name="reach"/> (<see cref="GroundMap.FreeWidth"/>). Null while the map can't tell (a narrow passage then
    /// costs a way nothing, and nothing moves).
    /// </summary>
    SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => null;

    /// <summary>
    /// A line of points put on the ground and checked as a whole, in one question (<see cref="GroundMap.GroundCurve"/>): each
    /// point between the ends at the height of the ground under it (followed along the surface, so a line over a hump or under
    /// an upper floor stays on its own ground), each at least <paramref name="clearance"/> off the edge of walkable ground, and
    /// the whole line walkable as <see cref="GroundPathClear"/> answers it. The ends stay as they are. Null where any of it
    /// fails or the map can't tell (the line is then not used).
    /// </summary>
    IReadOnlyList<Vector3>? GroundCurve(IReadOnlyList<Vector3> points, float clearance)
    {
        if (points.Count < 2) return null;
        var placed = new Vector3[points.Count];
        placed[0] = points[0];
        placed[^1] = points[^1];
        for (var i = 1; i < points.Count - 1; i++)
        {
            if (WallDistance(points[i], clearance) is not { } room || room.Distance < clearance - 0.01f) return null;
            placed[i] = room.At;
        }
        return GroundPathClear(placed) ? placed : null;
    }

    /// <summary>
    /// A random walkable point strictly inside the circle of <paramref name="radius"/> round <paramref name="centre"/>, on the
    /// centre's own ground (joined on foot to it inside the circle, at most <paramref name="rise"/> above or below it), drawn
    /// from <paramref name="seed"/>: the same seed and map give the same point (<see cref="GroundMap.RandomPointWithin"/>). Null
    /// when the point drawn misses (draw again with another seed) or the map can't tell (no varied end spot then).
    /// </summary>
    Vector3? RandomPointWithin(Vector3 centre, float radius, float rise, ulong seed) => null;

    /// <summary>
    /// The walkable point nearest <paramref name="point"/> within <paramref name="across"/> and <paramref name="rise"/> up or down, on ground
    /// joined to the character's at <paramref name="from"/> (a closed pocket, such as the top of a crystal's base, is passed over, also for a
    /// character in the air): <see cref="GroundMap.NearestJoined"/>. Null when there is none, or when the map can't tell yet (the ground round
    /// either point isn't built).
    /// </summary>
    Vector3? JoinedGroundNear(Vector3 point, float across, float rise, Vector3 from) => null;

    /// <summary>
    /// Ground to stand on near a goal that stands on none, nearest <paramref name="lean"/> first, at most <paramref name="most"/>
    /// (<see cref="GroundMap.StandIns"/>: within the range and rise of the goal, off closed pockets, with a clear line on the ground to the
    /// goal's foot). Empty where there is none or the map can't tell yet.
    /// </summary>
    IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most) => Array.Empty<Vector3>();

    /// <summary>
    /// How far the edge of walkable ground on the ground map lies inside the real wall (the radius its tiles were eroded by:
    /// <see cref="GroundSettings.AgentRadius"/>, 0.4 yalms on ordinary tiles, the lab tool's
    /// <c>--radius</c>): the answers above measure to the edge, so the real wall is this much further.
    /// Fine garden-gate tiles keep at least 0.5 yalms. Use the smaller ordinary margin on mixed routes.
    /// </summary>
    float WallMargin => GroundSettings.Game.AgentRadius;

    /// <summary>
    /// How far a straight line of flight could be lifted and still lie in free space all the way (<see cref="AirMap.FreeAbove"/>:
    /// the flight map's column intervals, the map's margin below any ceiling already kept). Null when the line isn't free or
    /// the map can't tell (nothing is then lifted).
    /// </summary>
    float? FreeHeight(Vector3 from, Vector3 to) => null;

    /// <summary>
    /// How long this plan may still search. The first way that works is always looked for; further candidates only while
    /// time is left, and they are dropped, not waited for, when it runs out. Infinite: no limit.
    /// </summary>
    TimeSpan SearchTime => Timeout.InfiniteTimeSpan;

    /// <summary>
    /// How long this plan may still spend on an extra search of <paramref name="kind"/>: <see cref="SearchTime"/> in game; the lab tool
    /// gives none to the kinds the plan in game dropped (<see cref="TripReplay.Dropped"/>) and all the time it wants to the rest.
    /// </summary>
    TimeSpan ExtraTime(RouteKind kind) => SearchTime;
}

/// <summary>How the destination's floor should be found once its tiles are available.</summary>
public enum RouteFloor { Exact, Nearby, Flag }

/// <summary>Where a trip starts and what the character may do.</summary>
/// <param name="Range">The trip is done this near the goal.</param>
/// <param name="MayFly">The caller lets it fly.</param>
/// <param name="MayMount">Mounting up is allowed (not carrying something a mount would drop, the zone allows mounts).</param>
/// <param name="WalkOff">
/// A small drop off a roof or ledge beside the goal may be walked off (<see cref="TripPlanner.MaxDrop"/>); false once the
/// game's collision said that edge isn't open (a railing, a wall, a gap under it), or walking off there was missed before
/// (<see cref="WalkOffMissed"/>).
/// </param>
public sealed record TripRequest(Vector3 From, Vector3 To, float Range, bool MayFly, bool MayMount, bool Mounted, bool Flying, bool Diving, bool WalkOff = true)
{
    /// <summary>The links this trip never takes, including when its route changes.</summary>
    public LinkRules Links { get; init; }
    /// <summary><see cref="WalkOff"/> is false because walking off there went wrong before on this trip, not because the edge isn't open.</summary>
    public bool WalkOffMissed { get; init; }
    /// <summary>The final on-foot approach to a measured standing position uses the caller's exact radius.</summary>
    public bool PreciseEnd { get; init; }
    /// <summary>
    /// The caller lets the trip end anywhere inside its range (an NPC, a vendor, an ordinary gathering node), so it ends at a
    /// varied spot on the side it arrives from (<see cref="EndSpot"/>). False (every exact end: a stand, a saved landing, a walk-up,
    /// a chase): the end is as the caller asked.
    /// </summary>
    public bool VariedEnd { get; init; }
    /// <summary>
    /// The caller's own range for a varied end (its reach to talk or gather: Travel asks the trip for a yalm less, as a margin for
    /// stopping on the way), which the end spot keeps inside (<see cref="SpotRange"/>); 0: the trip's range.
    /// </summary>
    public float EndRange { get; init; }
    /// <summary>
    /// Where other players stand near the goal (positions only, never who): a varied end spot keeps <see cref="EndSpot.AwayFromOthers"/>
    /// from each, so the character doesn't end on top of someone queuing at the same NPC or node, and a flight's landing keeps clear of them
    /// too (<see cref="LandingChoice.Crowded"/>) while another good one is near. Empty: nobody (exact mode too).
    /// </summary>
    public IReadOnlyList<Vector3> Occupied { get; init; } = Array.Empty<Vector3>();
    /// <summary>The range a varied end spot keeps inside: the caller's own (<see cref="EndRange"/>), never less than the trip's.</summary>
    internal float SpotRange => MathF.Max(Range, EndRange);
    /// <summary>
    /// How far above or below the goal an end still counts as there, wherever arrival is judged (the planner's ways, the trip's stop, a
    /// re-aimed trip): <see cref="TripPlanner.BesideRise"/> unless the caller says more (a big target reached from lower down: Travel's
    /// main aetherytes, whose plaza may lie several yalms below the crystal). Never less than that.
    /// </summary>
    public float Rise { get; init => field = float.IsFinite(value) ? MathF.Max(value, TripPlanner.BesideRise) : TripPlanner.BesideRise; } = TripPlanner.BesideRise;
    /// <summary>
    /// A flight lands on the first spot that works, whoever stands there (a landing the player saved, whose spot is the trip's goal);
    /// otherwise a spot better left gives way to a good one near it (<see cref="LandingChoice.BetterLeft"/>). An exact end
    /// (<see cref="PreciseEnd"/>) lands exactly too.
    /// </summary>
    public bool ExactLanding { get; init; }
    /// <summary>
    /// The caller mounts up straight after this walk (a walk out of a building, with a ride to follow at the door): Sprint isn't
    /// pressed on it, its minute's recast would be wasted (<see cref="Trip.SprintFrom"/>).
    /// </summary>
    public bool RideFollows { get; init; }
    public RouteFloor Floor { get; init; }
    /// <summary>The goal's height is its own, not the character's standing in for one nobody knows (<see cref="NavTripMaps.ResolveFloor"/>).</summary>
    public bool KnownHeight { get; init; }
    /// <summary>
    /// The trip lands on its goal itself (a vista on a plank or an awning the flight map has no free air over): a flight ending
    /// within <see cref="TripPlanner.LandingAcross"/> across and <see cref="TripPlanner.LandDepth"/> above the goal comes down on it,
    /// and the landing is strict (<see cref="Trip"/>: over the spot within a little, never down elsewhere).
    /// </summary>
    public bool LandOnGoal { get; init; }
    /// <summary>
    /// The trip lands anywhere inside this area (a vista's), as near its goal as there is a good floor with free air over it, and as
    /// strictly as <see cref="LandOnGoal"/>: inside it, or it fails before it moves. Null: no such area.
    /// </summary>
    public LandingArea? LandIn { get; init; }
    /// <summary>Only a landing on the spot itself will do: a walk there is no use, nor a landing anywhere else.</summary>
    internal bool LandsStrictly => LandOnGoal || LandIn != null;
    /// <summary>The original map point when To has been projected onto its floor.</summary>
    internal Vector3? FloorHint { get; init; }
    public double? MapWaitSeconds { get; init; }

    /// <summary>Flying or under water now.</summary>
    public bool InAir => Flying || Diving;
}

public enum LegKind : byte { Walk, Fly, Link, Crossing }

/// <summary>
/// One leg of a trip: walked (or ridden) on the ground, or flown (a flown leg that lands ends just over the ground), or a
/// link taken (<see cref="Link"/>: from its holder to its far end, its two points). A walk that steps off a roof or ledge
/// names the corner at its edge (<see cref="Drop"/>; the next corner is the ground below), -1 for none.
/// </summary>
public sealed record TripLeg(LegKind Kind, IReadOnlyList<Vector3> Points, AirMode Mode = AirMode.Fly, bool Land = false, NavLink? Link = null, int Drop = -1,
    GroundLink? Crossing = null)
{
    /// <summary>An unmounted swim that ends by crossing the waterline.</summary>
    public bool Surface { get; init; }

    /// <summary>Water-only legs can be swum unmounted.</summary>
    internal bool RequiresMount => Kind == LegKind.Fly && Mode != AirMode.Dive;

    /// <summary>A link taken, from its holder's spot to where it puts the character.</summary>
    public static TripLeg Taking(NavLink link) => new(LegKind.Link, new[] { link.From, link.To }, Link: link);

    /// <summary>
    /// How long it takes to go along it, by the <see cref="TripTimeModel"/>: walked, ridden or flown, a link taken, a ledge
    /// crossed. The plan's mounting, take-off and landing are not in it (<see cref="TripPlan.Estimate"/> has them).
    /// </summary>
    public float Seconds { get; init; }

    /// <summary>
    /// The radius its bends are to be rounded to by the humanising pass (<see cref="WaypointTurns"/>, at the speed it is moved
    /// at); 0: its corners stay corners (a walk with a crossing, an exact end), or the pass has rounded them already.
    /// </summary>
    internal float Turn { get; init; }

    /// <summary>
    /// Points (by index) kept through shaping. A walk keeps a crossing's ends and the
    /// corner leading up to it and the last stretch to an exact end. A shortcut's temporary pins last only until its joins are rounded.
    /// A flight keeps its first two corners, the corner over its landing and its water crossings. The pass updates the
    /// indices as it adds points.
    /// </summary>
    internal IReadOnlySet<int> Pinned { get; init; } = NoPins;

    /// <summary>Before shaping only. On an ordinary shortened walk the only pins are both ends of these stretches.</summary>
    internal IReadOnlyList<int>? ShortcutStarts { get; init; }

    /// <summary>Floor samples on the checked shortcuts and chords of their accepted arcs. Used only when a walk gets stuck.</summary>
    internal IReadOnlyList<(Vector3 From, Vector3 To)>? ShortcutLines { get; init; }

    /// <summary>After shaping, the second and later bends of each sharp ridden turn that includes a shortcut join.</summary>
    internal IReadOnlySet<int> ShortcutBends { get; init; } = NoPins;

    internal bool HasShortcut => ShortcutLines is { Count: > 0 } || ShortcutBends.Count > 0 || ShortcutStarts is { Count: > 0 };

    /// <summary>Time allowed for braking and turning at tight joins in the scored ride.</summary>
    internal float ShortcutTurnSeconds { get; init; }

    /// <summary>The first air corner pinned only to retain the departure direction, safe to leave behind on rejoining.</summary>
    internal Vector3? FirstDirection { get; init; }

    internal static readonly IReadOnlySet<int> NoPins = new HashSet<int>();

    /// <summary>
    /// How deep the trip may cut each sharp corner of a ridden walk (by index; <see cref="RiddenTurn.Room"/>): the room the map
    /// shows inside it. A corner not in it is cut no deeper than <see cref="RiddenTurn.SafeCut"/>.
    /// </summary>
    internal IReadOnlyDictionary<int, float> TurnRoom { get; init; } = NoRoom;

    private static readonly IReadOnlyDictionary<int, float> NoRoom = new Dictionary<int, float>();

    /// <summary>
    /// How far the trip's curve may swing out to the open side at each sharp corner of a ridden walk that has too little room inside (by
    /// index; <see cref="RiddenTurn.Swing"/>), as the map shows it. A corner not in it doesn't swing out.
    /// </summary>
    internal IReadOnlyDictionary<int, float> TurnOut { get; init; } = NoRoom;

    /// <summary>The corners (by index) of a flight that the mount is turned at standing; every other one is flown at speed (<see cref="AirSwing"/>).</summary>
    internal IReadOnlySet<int> Stands { get; init; } = NoPins;

    /// <summary>
    /// The corners (by index) of a flight that are left only nearer to them than elsewhere, and how near: turned for the next one sooner, the
    /// mount would leave the free air (<see cref="AirSwing.Close"/>). Worked out for the way as planned: a new start keeps the marks of the
    /// corners it keeps, and the end of a take-off ramp is passed as the ramp says, marked or not.
    /// </summary>
    internal IReadOnlyDictionary<int, float> Close { get; init; } = NoneClose;
    internal static readonly IReadOnlyDictionary<int, float> NoneClose = new Dictionary<int, float>();

    /// <summary>
    /// A flight from the ground that takes off forward: where along its points the take-off spot, the lift-off and the ramp's end lie
    /// (<see cref="ForwardTakeOff"/>); null: it takes off straight up (or starts in the air).
    /// </summary>
    internal TakeOffRamp? Ramp { get; init; }

    /// <summary>
    /// Better starts for this flight, best first, where the game's own collision shows room for them (<see cref="FlightStarts"/>); empty once
    /// that was asked (<see cref="TripPlan.CheckFlightStart"/>).
    /// </summary>
    internal IReadOnlyList<FlightStart> Starts { get; init; } = [];

    /// <summary>This flight with <paramref name="head"/> instead of its corners before <paramref name="next"/>: the corners named by index stay the same corners.</summary>
    internal TripLeg Starting(IReadOnlyList<Vector3> head, int next)
    {
        HashSet<int> Moved(IReadOnlySet<int> corners) => [.. corners.Where(c => c >= next).Select(c => c - next + head.Count)];
        return this with { Points = [.. head, .. Points.Skip(next)], Pinned = Moved(Pinned), Stands = Moved(Stands),
            Close = Close.Where(c => c.Key >= next).ToDictionary(c => c.Key - next + head.Count, c => c.Value), FirstDirection = null };
    }

    /// <summary>Along its corners, in yalms (a link: none, nothing is moved along).</summary>
    public float Length
    {
        get
        {
            if (Kind == LegKind.Link) return 0;
            var sum = 0f;
            for (var i = 1; i < Points.Count; i++) sum += Vector3.Distance(Points[i - 1], Points[i]);
            return sum;
        }
    }
}

/// <summary>A planned trip, or why there can't be one.</summary>
/// <param name="Note">A plain word on a choice made (the ground for a failed flight map), or empty.</param>
/// <param name="Retryable">The failure passes (the map round there is still being built): asking again shortly may work.</param>
public sealed record TripPlan(IReadOnlyList<TripLeg> Legs, bool MountFirst, string Note, string? Failure, bool Retryable = false)
{
    internal bool NeedsTiles { get; init; }

    /// <summary>
    /// The failure is the map's answer (no way to the goal on the built map), not a passing state: asked again from a few yalms
    /// away it says the same.
    /// </summary>
    internal bool MapAnswer { get; init; }
    /// <summary>A dive towards a goal that may not lie in the water: taken only where no walk gets there.</summary>
    internal bool LastResort { get; init; }
    /// <summary>Only the walk from a proposed landing failed. A ground route to the goal hasn't been ruled out.</summary>
    internal bool FlightOnlyRefusal { get; init; }
    /// <summary>The map has no ground near the goal at all (<see cref="PathEnd.GoalOffMesh"/>), so on foot no start gets there.</summary>
    internal bool GoalOffGround { get; init; }
    /// <summary>A ground start on a prop or off the map where a step aside could change the answer.</summary>
    internal bool StartBlocked { get; init; }

    /// <summary>How long the way should take, per kind (null for a failure, or a plan the time model hasn't seen).</summary>
    public TripSeconds? Estimate { get; init; }

    /// <summary>How long the way should take in all: its legs, plus mounting, take-off and landing.</summary>
    public float Seconds => (float)(Estimate?.Total ?? 0);

    /// <summary>What the way risks, in seconds (<see cref="RouteRisk"/>).</summary>
    public RouteRisk Risk { get; init; }

    /// <summary>Its time plus its risk: what the candidates were compared by.</summary>
    public float Score => Seconds + Risk.Seconds;

    /// <summary>Every candidate way the planner scored, as it scored them (none for a failure).</summary>
    public IReadOnlyList<RouteCandidate> Candidates { get; init; } = Array.Empty<RouteCandidate>();

    /// <summary>Which of <see cref="Candidates"/> this way is (-1: none).</summary>
    public int Chosen { get; init; } = -1;

    /// <summary>
    /// The second ways looked for and passed over, each in a few words for the log ("second ground: shares 72 % with the first"):
    /// too like the first, slower than the leeway, or none found.
    /// </summary>
    public IReadOnlyList<string> Passed { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Every way found, as estimated and priced before the choice (those slower than the leeway included), unshaped: for the lab tool's
    /// look at second ways on real zones (navlab secondroutes). Empty on a failure.
    /// </summary>
    internal IReadOnlyList<(RouteKind Kind, TripPlan Plan)> Considered { get; init; } = Array.Empty<(RouteKind, TripPlan)>();

    /// <summary>
    /// The point a second way passes through (its via point or waypoint; null for any other way): a trip that takes it keeps it for its
    /// re-plans (<see cref="TripVariation.Through"/>).
    /// </summary>
    public Vector3? Through { get; init; }

    /// <summary>The kind of way chosen (null for a failure).</summary>
    public RouteKind? Kind => Chosen >= 0 && Chosen < Candidates.Count ? Candidates[Chosen].Kind : null;

    /// <summary>The shipped and learned stuck spots' cost along its walks, in yalms on foot (beyond their length).</summary>
    internal float StuckYalms { get; init; }

    /// <summary>The zone exits other ways were left out for, for the log (<see cref="ExitGuard"/>).</summary>
    internal IReadOnlyList<ZoneExit> ExitsMet { get; init; } = Array.Empty<ZoneExit>();

    /// <summary>A walk of it runs on into ground whose map isn't built yet.</summary>
    internal bool Unbuilt { get; init; }

    /// <summary>The time model and the request it was estimated with, to estimate it again when its legs change.</summary>
    internal TripTimeModel? Times { get; init; }
    internal TripRequest? EstimatedFor { get; init; }

    /// <summary>
    /// The varied spot its last stretch ends at, inside the range of the goal (null: the end is as asked): a trip keeps it for its
    /// re-plans (<see cref="TripVariation.EndSpot"/>) and stops there, not at its usual distance from the goal.
    /// </summary>
    public Vector3? EndSpot { get; init; }

    /// <summary>
    /// The goal stood on no ground and the way was planned to this point of the ground inside the trip's range instead (a city aetheryte's
    /// crystal on its wide base); null: to the goal as asked.
    /// </summary>
    public Vector3? StandIn { get; init; }

    /// <summary>
    /// The plan with <paramref name="legs"/> instead of its own, its time estimated again (when it was estimated before). With
    /// <paramref name="candidateFollows"/> the chosen candidate's seconds move by what the change adds (the start of a flight
    /// moved after the choice); without, the candidate keeps the seconds it was scored with (the humanising pass's shaping;
    /// a choice among finished ways takes over each way's finished seconds itself).
    /// </summary>
    internal TripPlan Reestimated(IReadOnlyList<TripLeg> legs, bool candidateFollows)
    {
        var moved = this with { Legs = legs };
        if (Times == null || EstimatedFor == null) return moved;
        var estimated = Times.Estimate(moved, EstimatedFor);
        if (!candidateFollows || Chosen < 0 || Chosen >= Candidates.Count) return estimated;
        var chosen = Candidates[Chosen];
        var candidates = new List<RouteCandidate>(Candidates) { [Chosen] = chosen with { Seconds = chosen.Seconds + estimated.Seconds - Seconds } };
        return estimated with { Candidates = candidates };
    }

    /// <summary>Separate polylines, so a transfer never draws a line between boarding and arrival.</summary>
    internal MapPath? OverlayPath()
    {
        MapPath? next = null;
        var now = DateTime.UtcNow;
        for (var i = Legs.Count - 1; i >= 0; i--)
        {
            var leg = Legs[i];
            if (leg.Kind != LegKind.Link && leg.Points.Count > 1)
                next = new MapPath(leg.Points, leg.Kind == LegKind.Fly, now, next);
        }
        return next;
    }

    internal bool WalkToLaunch { get; init; }

    public static TripPlan Fail(string why, bool retryable = false) => new(Array.Empty<TripLeg>(), false, "", why, retryable);

    /// <summary>A grounded character whose take-off is obstructed can still ask the ground map for a way out.</summary>
    public TripPlan CheckDeparture(TripRequest request, Func<Vector3, Vector3, bool> crossesSolid, out TripRequest? walk,
        Func<Vector3, Vector3, bool>? airClear = null)
    {
        if (Failure == null && request.InAir && Legs.Count > 0 && Legs[0].Kind != LegKind.Fly)
        {
            walk = null;
            return Fail(L("The character left the ground while the walking route was being planned."), retryable: true);
        }
        var checkedPlan = CheckFlightStart(request.From, crossesSolid, request.Flying && !request.Diving ? airClear : null);
        walk = Failure == null && checkedPlan.Failure != null && request.MayFly && !request.InAir
            ? request with { MayFly = false } : null;
        return checkedPlan;
    }

    /// <summary>Check the approach to the first flight waypoint from where the character is now. The flight map
    /// only proves the way from that waypoint onwards; the character may also have moved while it was planning.</summary>
    public TripPlan CheckFlightStart(Vector3 position, Func<Vector3, Vector3, bool> crossesSolid,
        Func<Vector3, Vector3, bool>? airClear = null)
    {
        if (Failure != null || Legs.Count == 0 || Legs[0] is not { Kind: LegKind.Fly, Points.Count: > 1 } flight) return this;
        if (flight.Starts.Count > 0)
        {
            // Asked for where the character stood: moved on since, only the planned start's own rules know what to do.
            var start = Vector3.Distance(position, flight.Points[0]) > StartMoved ? null : flight.Starts.FirstOrDefault(s => s.Clear(crossesSolid));
            flight = (start?.Leg ?? flight) with { Starts = [] };
            var chosen = new List<TripLeg>(Legs) { [0] = flight };
            if (start != null) return Reestimated(chosen, candidateFollows: true);
            return (this with { Legs = chosen }).CheckFlightStart(position, crossesSolid, airClear);
        }
        if (flight.Ramp is { } ramp) return CheckRamp(position, crossesSolid, flight, ramp);
        var first = 1;
        // Rejoin a moving flight near its first segment, or just beyond the first bend. Only extend
        // the original tolerance with proof of free air on this map. Never skip a dive or the final hover.
        if (flight.Points[0] != position && flight.Points.Count > 2)
        {
            var p = flight.Points;
            // Without a ramp, p[1] is the snapped departure. Its pin protects take-off
            // shaping and need not pull a moving character back along this segment.
            if (OnSegment(position, p[1], p[2], 0.6f)) first = 2;
            else if (flight.Mode == AirMode.Fly && airClear != null)
            {
                const float drift = 1.5f;
                var lastAir = p.Count - (flight.Land ? 2 : 1);
                if (lastAir >= 2 && OnSegment(position, p[1], p[2], drift) && airClear(position, p[2])) first = 2;
                else if (lastAir >= 3 && Vector3.Dot(position - p[2], p[2] - p[1]) >= 0
                    && OnSegment(position, p[2], p[3], drift))
                {
                    // Return to a required corner even after flying past it. The drift allowance
                    // bounds distance across the segment, not how far along it we have travelled.
                    var join = flight.Pinned.Contains(2) && flight.FirstDirection != p[2] ? 2 : 3;
                    if (airClear(position, p[join])) first = join;
                }
            }
        }
        if (Vector3.DistanceSquared(position, flight.Points[first]) > 0.0001f && crossesSolid(position, flight.Points[first]))
            return Fail(L("There is no clear way from here to the start of the flight."));
        if (flight.Points[0] == position) return this;
        var legs = new List<TripLeg>(Legs)
        {
            [0] = flight.Starting([position], first) with { FirstDirection = first == 1 ? flight.FirstDirection : null },
        };
        // The first leg's length changed: its time and the estimate with it, and the candidate it was chosen as.
        return Reestimated(legs, candidateFollows: true);
    }

    /// <summary>The character this far from where its flight was planned from gets the planned start, not a better one.</summary>
    private const float StartMoved = 0.2f;

    /// <summary>The character this far (across) from where its forward take-off was planned from takes off straight up instead.</summary>
    private const float RampMoved = 1f;

    /// <summary>The character this far (across) from where its forward take-off was planned from doesn't creep round to face it.</summary>
    private const float CreepMoved = 0.2f;

    /// <summary>
    /// A forward take-off checked with the game's own collision ray: from the take-off spot (the character's feet, or the ground run's
    /// end) to the lift-off and on to the ramp's end (the ground run itself is the ground map's to judge: a ray along the ground would
    /// catch on its own bumps). Where the ray finds it blocked, today's straight-up start to the same ramp's end
    /// (<see cref="TakeOffRamp.Upward"/>), checked alike. A character that has moved off where it was planned from takes off from where it
    /// is: to the lift-off (where that still lies ahead) and the ramp's end, or straight to the ramp's end, each checked by the ray from
    /// there (never back to the free point over where it stood). Where none is clear, no flight.
    /// </summary>
    private TripPlan CheckRamp(Vector3 position, Func<Vector3, Vector3, bool> crossesSolid, TripLeg flight, TakeOffRamp ramp)
    {
        var points = flight.Points;
        var (lift, end) = (points[ramp.Lift], points[ramp.End]);
        if (Vector2.Distance(new(position.X, position.Z), new(points[0].X, points[0].Z)) > RampMoved)
        {
            var way = new Vector3(end.X - points[ramp.Spot].X, 0, end.Z - points[ramp.Spot].Z);
            var ahead = way.LengthSquared() > 1e-6f && Vector3.Dot(new Vector3(lift.X - position.X, 0, lift.Z - position.Z), Vector3.Normalize(way)) >= 1f;
            if (ahead && !crossesSolid(position, lift) && !crossesSolid(lift, end))
                return TakingOffFrom(flight, ramp, [position, lift, end], ramp with { Spot = 0, End = 2, Run = 0, Upward = null, CreepGround = 0 });
            if (!crossesSolid(position, end)) return TakingOffFrom(flight, ramp, [position, end], null);
            return Fail(L("There is no clear way from here to the start of the flight."));
        }
        var open = true;
        for (var i = ramp.Spot; open && i < ramp.End; i++)
            open = !crossesSolid(i == 0 ? position : points[i], points[i + 1]);
        if (open)
        {
            if (points[0] == position) return this;
            var here = new List<Vector3>(points) { [0] = position };
            // The ground round the spot was looked at for a creep from where it was planned: moved further, it no longer tells.
            var kept = Vector2.Distance(new(position.X, position.Z), new(points[0].X, points[0].Z)) > CreepMoved ? ramp with { CreepGround = 0 } : ramp;
            return Reestimated(new List<TripLeg>(Legs) { [0] = flight with { Points = here, Ramp = kept } }, candidateFollows: true);
        }
        if (ramp.Upward is not { } up || crossesSolid(position, up[1]) || crossesSolid(up[1], up[2]))
            return Fail(L("There is no clear way from here to the start of the flight."));
        // Straight up to the ramp's end: the take-off's corners give way to the free point over the character.
        return TakingOffFrom(flight, ramp, [position, up[1], up[2]], null);
    }

    /// <summary>
    /// The plan with its first flight's take-off (every corner up to the ramp's end) given way to <paramref name="head"/>, which ends at the
    /// ramp's end: the corners of the head after the first are pinned, as are the flight's own pinned corners after the ramp;
    /// the leg takes off as <paramref name="taking"/> says (null: not forward).
    /// </summary>
    private TripPlan TakingOffFrom(TripLeg flight, TakeOffRamp ramp, IReadOnlyList<Vector3> head, TakeOffRamp? taking)
    {
        var taken = flight.Starting(head, ramp.End + 1);
        taken = taken with { Pinned = new HashSet<int>(taken.Pinned.Concat(Enumerable.Range(1, head.Count - 1))), Ramp = taking };
        return Reestimated(new List<TripLeg>(Legs) { [0] = taken }, candidateFollows: true);
    }

    private static bool OnSegment(Vector3 point, Vector3 from, Vector3 to, float tolerance)
    {
        var segment = to - from;
        var lengthSquared = segment.LengthSquared();
        if (lengthSquared < 0.0001f) return false;
        var along = Vector3.Dot(point - from, segment) / lengthSquared;
        return along is > 0 and <= 1 && Vector3.DistanceSquared(point, from + along * segment) <= tolerance * tolerance;
    }
}

/// <summary>
/// Plans a trip as candidate ways, each with its time and its risk (<see cref="RouteRisk"/>), and takes one of them
/// (<see cref="RouteChoice"/>). Whether a way exists at all is decided by the rules below (ledges, roofs, gates, tunnels,
/// the flight's start); only the ways that exist are scored. On the ground the map's path is taken (its goal is the
/// nearest floor joined to the start, so a closed pocket such as the hollow inside a rock is never chosen); one that ends
/// right beside the goal counts as getting there.
/// Where flying is allowed and the trip is long (or can't be walked) it is flown: up into the free space over the
/// character, along the flight map to the free space nearest the goal that the flight can reach, down onto the ground
/// straight below, and the rest walked. A goal with no open air near it (in a tunnel, under an overhang) is flown to the
/// nearest point of the ground joined on foot to it that has open air over it (the tunnel's mouth), from the ground or
/// from the air alike. A zone whose flight map couldn't be made goes on the ground with a plain word, never quietly.
/// On the ground the zone's links (lifts, ferries, shards, cosmoliners, a ward's other half) are taken where they make
/// the way quicker or are the only way (<see cref="LinkPlanner"/>). Where the character may fly and a flight exists, a trip
/// of <see cref="FlyFrom"/> or more is flown and the ground is kept only as the fallback; otherwise the walk (or ride) and
/// the way over links compete by score. Flights and links are never combined. A second way on the ground and a second flight,
/// each really another than the first (<see cref="RouteOverlap"/>), join the candidates where they exist (<see cref="SecondGround"/>,
/// <see cref="SecondFlight"/>). Runs on the thread pool.
/// </summary>
/// <remarks>
/// Stage 4 adds the shipped fix table and the stuck spots learned on this PC here, before the searches: blocked spots
/// and replacement goals. They are left for stage 4 because they are mostly about the special places that stage maps
/// (doors, gates, Cosmic stages, houses), and the learned spots need the stuck reports stage 3 starts to collect.
/// </remarks>
public static partial class TripPlanner
{
    /// <summary>Further than this on the ground, ride.</summary>
    public const float RideFrom = 40f;
    /// <summary>A way at least this long is flown where flying is allowed (the owner's rule; shorter ways are walked).</summary>
    public const float FlyFrom = 40f;
    /// <summary>A flight that lands ends this high over the ground (then the mount is brought down).</summary>
    public const float Hover = 1f;
    /// <summary>The free space under a flight's end must reach the ground within this.</summary>
    internal const float LandDepth = 12f;
    /// <summary>Looking for a tunnel's mouth: every this many yalms out along the walking path from the goal.</summary>
    private const float MouthStep = 6f;
    /// <summary>A tunnel's mouth is looked for this far out along the walking path at most.</summary>
    private const float MouthReach = 300f;
    /// <summary>A way ending this near the goal (or within the trip's range) and this little above or below counts as there.</summary>
    internal const float Beside = 1.5f, BesideRise = 3f;

    /// <param name="links">
    /// The zone's links usable now (lifts, ferries, shards, cosmoliners …; see <see cref="LinkPlanner"/>), taken on the
    /// ground when they make the way quicker or are the only way. Null or empty: walking and flying only.
    /// </param>
    /// <param name="variation">
    /// The trip's seed and exact mode, the same for every plan of one trip. Null: exact mode (seed 0), so a caller that
    /// names no seed never varies by accident.
    /// </param>
    /// <param name="times">
    /// The speeds and fixed times the plan's estimate is made from (null: <see cref="TripTimeModel.Starting"/>); the
    /// values measured on this PC come in here. Its speeds also size the corner arcs (<see cref="WaypointTurns"/>).
    /// </param>
    /// <param name="exits">
    /// The zone's exits as read now (<see cref="ZoneExit.Compared"/>): no way enters one (<see cref="ExitGuard"/>). Null or empty: none known.
    /// </param>
    public static async Task<TripPlan> Plan(ITripMaps maps, TripRequest r, CancellationToken cancel, IReadOnlyList<NavLink>? links = null,
        TripVariation? variation = null, TripTimeModel? times = null, IReadOnlyList<ZoneExit>? exits = null)
    {
        if (exits is not { Count: > 0 }) return await Planned(maps, r, cancel, links, variation, times, null).ConfigureAwait(false);
        var guard = new ExitGuard(exits, r);
        var plan = await Planned(maps, r, cancel, links, variation, times, guard).ConfigureAwait(false);
        // Every way left out for a box only the game's memory vouches for: it may be read wrong, and a trip that worked must go on working.
        if (plan.Failure != null && guard.Met.Any(e => !e.Listed))
            plan = await Planned(maps, r, cancel, links, variation, times, guard.ListedOnly()).ConfigureAwait(false);
        return guard.Met.Count == 0 ? plan : plan with { ExitsMet = guard.Met };
    }

    private static async Task<TripPlan> Planned(ITripMaps maps, TripRequest r, CancellationToken cancel, IReadOnlyList<NavLink>? links,
        TripVariation? variation, TripTimeModel? times, ExitGuard? exits)
    {
        var ways = new Ways(exits);
        var model = times ?? TripTimeModel.Starting;
        var trip = variation ?? TripVariation.ExactMode;
        var failure = await Route(maps, r, cancel, links, ways, Turns.Of(model), trip, model).ConfigureAwait(false);
        Vector3? standIn = null;
        if (failure != null)
        {
            // Asked after the failed plan, whose walks have waited for the ground round the goal to be built. Each stand-in in turn, the
            // first the character gets to winning; none: the plan's own failure, which says why the goal itself can't be reached.
            var asked = r;
            foreach (var aimed in StandIns(maps, asked))
            {
                ways = new Ways(exits);
                if (await Route(maps, aimed, cancel, links, ways, Turns.Of(model), trip, model).ConfigureAwait(false) is { } missed)
                {
                    // The map round it isn't built yet: ask again shortly, not the next stand-in.
                    if (missed.Retryable) return missed;
                    continue;
                }
                if (await WalkedInside(maps, asked, aimed, ways, Turns.Of(model), cancel).ConfigureAwait(false) is { } shortOf)
                {
                    // The map round it isn't built yet: ask again shortly, not the next stand-in.
                    if (shortOf.Retryable) return shortOf;
                    continue;
                }
                // The walk on to the stand-in was added to ways already looked at.
                if (exits != null && ways.Found.RemoveAll(w => exits.Refuses(w.Plan)) > 0 && ways.Found.Count == 0) continue;
                (r, standIn) = (aimed, aimed.To);
                break;
            }
            if (standIn == null) return failure;
        }
        var taken = await Taken(maps, r, ways, Priced(maps, r, ways, model, cancel), trip, cancel).ConfigureAwait(false) with { StandIn = standIn };
        if (r.InAir || taken.Legs is not [{ Kind: LegKind.Fly } flight, ..] || FlightStarts.Of(maps, flight, model) is not { Count: > 0 } starts) return taken;
        if (exits != null) starts = [.. starts.Where(s => exits.Entered([s.Leg]) == null)];
        return taken with { Legs = [flight with { Starts = starts }, .. taken.Legs.Skip(1)] };
    }

    /// <summary>
    /// The ground map puts a goal on the ground within this across and this up or down (<see cref="GroundMap.FindPath"/>'s own reach, which
    /// the maps' walks use): a goal with no ground of the character's in that box is off the map for a walk.
    /// </summary>
    internal const float GoalSnapAcross = 3f, GoalSnapRise = 5f;

    /// <summary>
    /// For a goal that stands on no ground (a city aetheryte's crystal, its base about 4.5 yalms in radius, wider than
    /// <see cref="GoalSnapAcross"/>) with a range that reaches further: the request aimed at ground within the range (and the request's
    /// <see cref="TripRequest.Rise"/> up or down), each of the map's stand-ins in turn (<see cref="ITripMaps.StandIns"/>: off closed pockets
    /// such as the base's own top, with a clear line on the ground to the goal's foot, nearest the character's side first); the planner keeps
    /// the first the character can get to. The trip keeps the caller's request, so it is done where this way ends, inside the range. None
    /// where that doesn't apply: an exact standing spot (stays exact), ground of the character's beside the goal already (the plan failed for
    /// another reason), none within the range, or a map that can't tell yet. A varied end spot is left out (it could fall outside the
    /// caller's range round the goal).
    /// </summary>
    private static IEnumerable<TripRequest> StandIns(ITripMaps maps, TripRequest r)
    {
        if (r.PreciseEnd || r.LandIn != null || r.Range <= GoalSnapAcross) yield break;
        if (maps.JoinedGroundNear(r.To, GoalSnapAcross, GoalSnapRise, r.From) != null) yield break;
        // Looked for from a little towards the character, so the ground on its side of the base comes first, not the far side's.
        var towards = new Vector2(r.From.X - r.To.X, r.From.Z - r.To.Z);
        var lean = towards.LengthSquared() > 1e-4f ? r.To + new Vector3(towards.X, 0, towards.Y) * (StandInLean / towards.Length()) : r.To;
        foreach (var at in maps.StandIns(r.To, r.Range, r.Rise, r.From, lean, StandInTries))
            // The stand-in is ground to stand on: arriving there is judged as usual, not with the caller's allowance for the goal.
            if (Near(at, r.To, r.Range, r.Rise)) yield return r with { To = at, Range = Beside, VariedEnd = false, EndRange = 0, Rise = BesideRise };
    }

    /// <summary>The stand-in is looked for round a point this far from the goal towards the character (yalms).</summary>
    private const float StandInLean = 1f;
    /// <summary>At most this many stand-ins are planned to, one after another, before the plan's own failure stands.</summary>
    private const int StandInTries = 3;

    /// <summary>
    /// The ways planned to a stand-in (<see cref="StandIn"/>) whose end isn't inside the caller's range round the goal (a flight lands up to
    /// <see cref="Beside"/> from the stand-in, which may lie at the range's edge) get a walk on from where they end to the stand-in itself; a
    /// way that can't is dropped. Null when ways are left; the failure when none is.
    /// </summary>
    private static async Task<TripPlan?> WalkedInside(ITripMaps maps, TripRequest asked, TripRequest aimed, Ways ways, Turns turns, CancellationToken cancel)
    {
        for (var i = ways.Found.Count - 1; i >= 0; i--)
        {
            var (kind, plan, fallback) = ways.Found[i];
            if (plan.Legs.Count == 0) continue;
            var last = plan.Legs[^1];
            var end = last.Points[^1];
            var landed = last is { Kind: LegKind.Fly, Land: true };
            if (landed) end.Y -= Hover;
            if (GetsThere(end, asked.To, asked.Range, asked.Rise)) continue;
            var walk = await maps.Walk(end, aimed.To, cancel).ConfigureAwait(false);
            if (!walk.IsReady) return NotAnswered(walk.Status, L("the ground beside the goal"));
            if (walk.Value is { } path && Joined(path, maps, aimed.To) && path.Corners.Count >= 2 && GetsThere(path.Corners[^1], asked.To, asked.Range, asked.Rise))
            {
                var legs = plan.Legs.ToList();
                // Landed or walked, the character is on its mount when it was on the way there.
                AddGround(legs, path.Corners, path.Links, aimed, landed || plan.MountFirst || aimed.Mounted ? turns.Riding : turns.Running);
                ways.Found[i] = (kind, plan with { Legs = legs }, fallback);
            }
            else ways.Found.RemoveAt(i);
        }
        return ways.Found.Count > 0 ? null : MapFailure(L("No way there: the goal stands on no ground, and no way ends inside the range round it."), false, goalSide: true);
    }

    /// <summary>
    /// The corner arcs' radii (<see cref="WaypointTurns"/>) at the time model's speeds: running and riding on the ground,
    /// flying; the same speeds the way's time is estimated at.
    /// </summary>
    private readonly record struct Turns(float Running, float Riding, float Flying)
    {
        public static Turns Of(TripTimeModel m) => new(WaypointTurns.Radius(m.RunSpeed, flying: false),
            WaypointTurns.Radius(m.RideSpeed, flying: false), WaypointTurns.Radius(m.FlySpeed, flying: true));

        /// <summary>On the ground, on the mount or on foot.</summary>
        public float Ground(bool mounted) => mounted ? Riding : Running;
    }

    /// <summary>The candidate ways found for a trip: each with its kind, and whether it is only the fallback.</summary>
    private sealed class Ways(ExitGuard? exits)
    {
        /// <summary>Whether a way leads out of the zone (<see cref="ExitGuard"/>).</summary>
        public bool LeadsOut(TripPlan plan) => exits?.Refuses(plan) == true;
        public ExitGuard? Exits => exits;

        public readonly List<(RouteKind Kind, TripPlan Plan, bool Fallback)> Found = new();
        /// <summary>Extra candidates whose search was dropped for time.</summary>
        public readonly List<RouteKind> Dropped = new();
        /// <summary>Second ways looked for and passed over, for the log.</summary>
        public readonly List<string> Passed = new();
        /// <summary>The time the plan's extra searches have taken so far: together they get <see cref="ExtraMost"/> at most.</summary>
        public TimeSpan ExtraSpent;
        /// <summary>
        /// A re-plan keeping the second way whose plain way is now that same way (<see cref="TripVariation.Through"/> passed, or on it): the
        /// plain kind is kept instead (null: keep as asked).
        /// </summary>
        public RouteKind? KeepInstead;

        /// <summary>Adds a way that works; a failure is handed back instead (null: added).</summary>
        public TripPlan? Add(RouteKind kind, TripPlan plan, bool fallback = false)
        {
            if (plan.Failure != null) return plan;
            if (LeadsOut(plan))
            {
                Passed.Add($"{RouteChoice.Name(kind)}: enters a zone exit");
                return MapFailure(L($"No way there: {WalkLeadsOut}."), needsTiles: false, goalSide: true);
            }
            Found.Add((kind, plan, fallback));
            return null;
        }
    }

    /// <summary>The ways the choice is made among, each with its time and risk, and everything that was looked at, for the log.</summary>
    private sealed record PricedWays(IReadOnlyList<TripPlan> Plans, IReadOnlyList<RouteCandidate> Candidates, IReadOnlyList<(RouteKind, TripPlan)> Considered);

    /// <summary>
    /// Each way's time and risk. A second way slower than the leeway behind the best is passed over (it could never be taken; the log says so).
    /// </summary>
    private static PricedWays Priced(ITripMaps maps, TripRequest r, Ways ways, TripTimeModel model, CancellationToken cancel)
    {
        var plans = new List<TripPlan>();
        var candidates = new List<RouteCandidate>();
        foreach (var (kind, found, fallback) in ways.Found)
        {
            // Pricing a way's risk asks the map: a cancelled plan stops here.
            cancel.ThrowIfCancellationRequested();
            var estimated = model.Estimate(found, r);
            var risked = estimated with { Risk = RouteRisk.Of(estimated, r, maps, cancel) };
            plans.Add(risked);
            candidates.Add(new RouteCandidate(kind, risked.Seconds, risked.Risk, fallback) { Paid = found.Legs.Any(l => l.Link is { Paid: true }) });
        }
        var considered = new (RouteKind, TripPlan)[plans.Count];
        for (var i = 0; i < plans.Count; i++) considered[i] = (candidates[i].Kind, plans[i]);
        var best = float.PositiveInfinity;
        foreach (var c in candidates)
            if (!c.Fallback) best = MathF.Min(best, c.Score);
        for (var i = candidates.Count - 1; i >= 0 && float.IsFinite(best); i--)
        {
            if (!RouteChoice.IsSecond(candidates[i].Kind) || candidates[i].Score <= best + RouteChoice.Leeway(best)) continue;
            ways.Passed.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{RouteChoice.Name(candidates[i].Kind)}: slower than the leeway (score {candidates[i].Score:0.0} against {best:0.0})"));
            candidates.RemoveAt(i);
            plans.RemoveAt(i);
        }
        foreach (var kind in ways.Dropped) candidates.Add(new RouteCandidate(kind, 0, default, Dropped: true));
        return new PricedWays(plans, candidates, considered);
    }

    /// <summary>A way this many seconds too slow for the choice is finished all the same: finishing may shorten it a little.</summary>
    private const float FinishingGains = 1f;

    /// <summary>
    /// The way taken, finished: its end placed (<see cref="EndSpot"/>), then shaped (<see cref="HumanisingPass"/>). It carries every candidate for
    /// the log. The first plan of a trip on the ground finishes every way that may still be taken and chooses among the finished ones,
    /// the quickest first, so one too slow for the choice is not finished at all. A flight is chosen by score before it is finished, and so is a
    /// re-plan's way: that one keeps its kind (<see cref="TripVariation.Keep"/>) or takes the best after getting stuck.
    /// </summary>
    private static async Task<TripPlan> Taken(ITripMaps maps, TripRequest r, Ways ways, PricedWays priced, TripVariation trip, CancellationToken cancel)
    {
        async Task<TripPlan> Finished(int i)
        {
            var way = priced.Plans[i] with { Candidates = priced.Candidates, Chosen = i, Passed = ways.Passed.ToArray(), Considered = priced.Considered };
            // The end spot before the shaping: its walk is shaped like the rest (the spot itself, the leg's end, never moves).
            var placed = await EndSpot.Place(maps, r, way, trip, cancel).ConfigureAwait(false);
            if (ways.Exits?.Entered(placed.Legs) != null) placed = way;
            var shaped = HumanisingPass.Run(maps, placed, trip, cancel);
            // Only its shaping took it into an exit: as it was found.
            return ways.Exits?.Entered(shaped.Legs) != null ? HumanisingPass.Unshaped(maps, placed) : shaped;
        }

        var candidates = priced.Candidates.ToArray();
        var open = Enumerable.Range(0, priced.Plans.Count).Where(i => !candidates[i].Fallback).OrderBy(i => candidates[i].Score).ToList();
        if (open.Count < 2 || trip.TakeBest || trip.Keep != null || ways.KeepInstead != null
            || open.Exists(i => candidates[i].Kind is RouteKind.Flight or RouteKind.SecondFlight))
            return await Finished(RouteChoice.Choose(candidates, ways.KeepInstead is { } instead ? trip with { Keep = instead } : trip)).ConfigureAwait(false);

        var finished = new TripPlan?[candidates.Length];
        var quickest = float.PositiveInfinity;
        foreach (var i in open)
        {
            var most = RouteChoice.IsSecond(candidates[i].Kind) ? RouteChoice.CalmLimit(quickest) : quickest + RouteChoice.CalmSeconds;
            if (candidates[i].Score > most + FinishingGains) continue;
            try
            {
                var way = await Finished(i).ConfigureAwait(false);
                candidates[i] = candidates[i] with { Seconds = way.Seconds, Shape = WayShape.Of(way, r) };
                finished[i] = way;
                quickest = MathF.Min(quickest, candidates[i].Score);
            }
            // Another way is finished already: this one is only left out, as an extra way whose search fails is (Extra).
            catch (Exception e) when (float.IsFinite(quickest) && !cancel.IsCancellationRequested)
            {
                ways.Passed.Add($"{RouteChoice.Name(candidates[i].Kind)}: finishing it failed ({e.GetType().Name})");
            }
        }
        var taken = RouteChoice.ChooseFinished(candidates, trip);
        return finished[taken]! with { Candidates = candidates, Chosen = taken, Passed = ways.Passed.ToArray() };
    }

    /// <summary>An extra candidate is looked for only with at least this much of the plan's time left.</summary>
    private static readonly TimeSpan ExtraLeast = TimeSpan.FromSeconds(1);
    /// <summary>
    /// A plan's extra candidates get at most this long together, whatever is left: the character stands waiting for its plan, and
    /// a way that works is there already.
    /// </summary>
    internal static readonly TimeSpan ExtraMost = TimeSpan.FromSeconds(3);

    /// <summary>
    /// An extra candidate's search, once a way that works is there: run only while the plan's time allows
    /// (<see cref="ITripMaps.ExtraTime"/>, and what is left of <see cref="ExtraMost"/> after the plan's other extra searches) and
    /// dropped (null, and <paramref name="kind"/> noted as dropped), not waited for, when it runs out. The search is started on the
    /// thread pool, so even one that doesn't wait on anything (a flight search) is let go when its time is up. The trip's own
    /// cancelling still cancels it. A search that fails (throws) is noted for the log and gives no candidate: the plan keeps the way
    /// that works.
    /// </summary>
    private static async Task<T?> Extra<T>(ITripMaps maps, Ways ways, RouteKind kind, Func<CancellationToken, Task<T>> search, CancellationToken cancel)
        where T : class?
    {
        var left = maps.ExtraTime(kind);
        var share = ExtraMost - ways.ExtraSpent;
        if (left != Timeout.InfiniteTimeSpan && (left < ExtraLeast || share < ExtraLeast))
        {
            ways.Dropped.Add(kind);
            return null;
        }
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        if (left != Timeout.InfiniteTimeSpan) budget.CancelAfter(left < share ? left : share);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { return await Task.Run(() => search(budget.Token), budget.Token).WaitAsync(budget.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            ways.Dropped.Add(kind);
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ways.Passed.Add($"{RouteChoice.Name(kind)}: its search failed ({e.GetType().Name})");
            return null;
        }
        finally { ways.ExtraSpent += clock.Elapsed; }
    }

    /// <summary>The ways there are (into <paramref name="ways"/>, without their times), or why there is none.</summary>
    /// <param name="model">The time model: what taking a link costs (in yalms on foot, so the search prices links as the estimate does), and the take-off's measured distance and climb.</param>
    private static async Task<TripPlan?> Route(ITripMaps maps, TripRequest r, CancellationToken cancel, IReadOnlyList<NavLink>? links, Ways ways, Turns turns,
        TripVariation variation, TripTimeModel model)
    {
        if (r.InAir)
        {
            var (fromAir, made) = await FromTheAir(maps, r, cancel, turns, variation, model, ways.Exits).ConfigureAwait(false);
            if (ways.Add(RouteKind.Flight, fromAir) is { } failed) return failed;
            if (made != null) await AddSecondFlight(maps, r, ways, made, fromAir, cancel, turns, variation, model).ConfigureAwait(false);
            return null;
        }
        if (r.LandIn != null) return await IntoTheArea(maps, r, ways, cancel, turns, variation, model).ConfigureAwait(false);
        Func<NavLink, float> linkCost = model.LinkYalms;

        // Far enough to be flown whatever the ground says: the flight first, as the walk there waits for every part of the map on its way.
        (TripPlan? Plan, string Why, FlightMade? Made)? askedFlight = null;
        if (maps.FlightNow && FlownAnyway(r, variation))
        {
            var early = await Flown(maps, r, r.From, cancel, turns, variation, model, ways.Exits).ConfigureAwait(false);
            if (early.Plan is { Failure: null, LastResort: false, Unbuilt: false } sure && WalkAfterFlight(sure) < FlyFrom)
            {
                ways.Add(RouteKind.Flight, sure);
                if (early.Made != null) await AddSecondFlight(maps, r, ways, early.Made, sure, cancel, turns, variation, model).ConfigureAwait(false);
                ways.Passed.Add("the ground: not asked, the flight was found first");
                return null;
            }
            // None, or not a plain one: the ground has its say. One that failed for ground still being built is looked for again after it.
            if (early.Plan is not ({ Retryable: true } or { NeedsTiles: true } or { Unbuilt: true })) askedFlight = early;
        }

        var walk = await maps.Walk(r.From, r.To, cancel).ConfigureAwait(false);
        if (walk.Status != NavStatus.Ready || walk.Value is not { } ground) return NotAnswered(walk.Status, L("the ground"));
        var (onFoot, why, passing) = Judge(ground, r.To, r.Range, maps, r.Rise);
        var goalSide = GoalSide(ground, maps, r);
        var corners = ground.Corners;
        var drop = -1;
        var length = ground.Corners.Count > 0 ? ground.Length : Vector3.Distance(r.From, r.To);
        var routingCost = ground.RoutingCost;
        var stuck = StuckYalms(ground.RoutingCost, ground.Corners, ground.Length, ground.Links);
        var crossesRepeatedSpot = ground.CrossesRepeatedSpot;
        IReadOnlyList<GroundCrossing> downCrossings = Array.Empty<GroundCrossing>();
        // Whether the walk that would be taken gets right to the goal's floor (complete, over no drop or jump of the map's own).
        var walkJoined = JoinedAtGoal(ground, r, maps);
        // Standing on a roof or a ledge beside the goal (an island of its own): a small drop is walked off.
        if (!onFoot && why != ClosedGate && await OffTheEdge(maps, r, ground, cancel).ConfigureAwait(false) is var (down, edge, noWayDown, penalty, repeated, crossed, streetJoined))
        {
            if (down != null)
            {
                corners = down;
                drop = edge;
                downCrossings = crossed;
                length = Length(down);
                routingCost = length + penalty;
                // A walked-off roof and the street below are walk-overs only: their whole extra cost is stuck spots and fixes.
                stuck = penalty;
                crossesRepeatedSpot = repeated;
                walkJoined = streetJoined;
                onFoot = true;
            }
            // The character's own ground is wide and only the way's end is on an edge (the surface of a lake over a point on its bed): the
            // map's answer about the goal. Unsticking the character can't help, and it isn't the one on a roof.
            else if (noWayDown != null && goalSide && !AboveTheMap(r, ground))
                why = L($"the way ends on a roof or ledge {Flat(ground.Corners[^1], r.To):0} yalms beside it, not joined on foot to its ground");
            else if (noWayDown != null) (why, goalSide) = (noWayDown, false);
        }
        // A walk out of the zone is no way there, whatever the map finds at its end.
        if (onFoot && ways.LeadsOut(Walked(r, corners, drop, downCrossings, ground, length, stuck, "", turns)))
            (onFoot, walkJoined, why, goalSide) = (false, false, WalkLeadsOut, true);
        // Even a perfect shortcut cannot beat the distance between the map's endpoints. Only do the
        // shortcut search before trying flight when it might bring the walk under the flight threshold.
        // A trip that lands on its goal (a vista's plank) always flies: a walk there never stands on the spot.
        var wantsAir = r.MayFly && (r.Mounted || r.MayMount) && (r.LandOnGoal || !onFoot || length >= FlyFrom);
        var note = "";
        TripPlan? primary = null;
        if (wantsAir && onFoot && !r.LandOnGoal && corners.Count >= 2 && Vector3.Distance(corners[0], corners[^1]) < FlyFrom)
        {
            primary = PrimaryWalk();
            if (primary.Legs is [{ ShortcutStarts: not null } shortened]) wantsAir = shortened.Length >= FlyFrom;
        }
        string? failure = null;
        var ridesOut = false;
        if (wantsAir)
        {
            var flight = await maps.FlightReady(cancel).ConfigureAwait(false);
            if (flight == NavStatus.Ready)
            {
                var (flown, flightWhy, made) = askedFlight ?? await Flown(maps, r, r.From, cancel, turns, variation, model, ways.Exits).ConfigureAwait(false);
                // Shut in where it stands (a cave, a hall, a town under a dome): ridden out on foot's own way, and flown from there.
                // Not across a spot the walk failed at again and again while links may lead round it.
                if (onFoot && drop < 0 && !r.LandOnGoal && !(crossesRepeatedSpot && links is { Count: > 0 }) && (flown == null || flown.Failure == null && WalkAfterFlight(flown) >= FlyFrom)
                    && await Extra(maps, ways, RouteKind.Flight, budget => RideOut(maps, r, ground, budget, turns, variation, model, ways.Exits), cancel).ConfigureAwait(false) is { } rideOut
                    && !ways.LeadsOut(rideOut))
                {
                    primary ??= PrimaryWalk();
                    var seconds = model.Estimate(rideOut, r).Seconds + RideOutStop;
                    if (seconds < model.Estimate(primary, r).Seconds && (flown == null || seconds < model.Estimate(flown, r).Seconds))
                    {
                        ways.Add(RouteKind.Flight, rideOut);
                        if (links is not { Count: > 0 })
                        {
                            ways.Add(RouteKind.Ground, primary, fallback: true);
                            return null;
                        }
                        // A lift or ferry can still be quicker: they are looked at below.
                        ridesOut = true;
                    }
                }
                if (ridesOut) note = "";
                else if (flown is { LastResort: true } && onFoot && !r.LandOnGoal)
                    note = L("Taking the walking route because no flight to the goal was found.");
                else if (flown != null)
                {
                    if (flown.Failure == null)
                    {
                        // A flight exists: it is taken (or the second flight); the ground is kept only as the fallback (and for the log).
                        ways.Add(RouteKind.Flight, flown);
                        if (made != null) await AddSecondFlight(maps, r, ways, made, flown, cancel, turns, variation, model).ConfigureAwait(false);
                        if (onFoot) ways.Add(RouteKind.Ground, primary ?? Walked(r, corners, drop, downCrossings, ground, length, stuck, note, turns), fallback: true);
                        return null;
                    }
                    // The walk the judge accepted (over a jump, a drop or off a roof, or ending short within range) beats a failed flight,
                    // unless the flight failed only for a map still being built: then it is asked again, as long as the walk isn't plainly joined.
                    var flightPending = flown.Retryable || flown.NeedsTiles || flown.Unbuilt;
                    if (!onFoot || r.LandOnGoal || flightPending && !walkJoined)
                    {
                        // Keep the flight's reason for recovery, but remember whether the direct walk also refused the goal.
                        var groundRefused = !onFoot && !passing && goalSide;
                        return flown with { FlightOnlyRefusal = !groundRefused, GoalOffGround = ground.End == PathEnd.GoalOffMesh };
                    }
                    note = L("Taking the walking route because no flight to the goal was found.");
                }
                else if (!onFoot || r.LandOnGoal) failure = L($"No way there: {why}, and {flightWhy}.");
                else note = L($"No way through the air was found ({flightWhy}); going on the ground.");
            }
            else if (!onFoot || r.LandOnGoal)
            {
                var noFlight = NoFlight(flight);
                failure = L($"No way there: {why}, and {noFlight}.");
                passing |= flight == NavStatus.NotReady;
            }
            else note = flight == NavStatus.NoFlightMap ? L("This zone's flight map couldn't be made; going on the ground.")
                : flight == NavStatus.NotReady ? L("This zone's flight map isn't ready yet; going on the ground.") : "";
        }
        // No flight that lands on the goal: the walk is no use to it (it never stands on a vista's plank).
        if (wantsAir && r.LandOnGoal)
            return MapFailure(failure ?? L("No open air close enough over the spot to land right on it."), passing, goalSide: false);

        if (onFoot) primary ??= PrimaryWalk();
        // Price the walk that will be taken. Secondary ways retain their via point and link walks
        // their exact approaches, so neither can assume these savings. Keep costs for forced detours.
        var walkCost = routingCost;
        var originalCeiling = routingCost + LeewayYalms(routingCost);
        var ceiling = originalCeiling;
        if (links is { Count: > 0 } && !crossesRepeatedSpot && primary?.Legs is [{ ShortcutStarts: not null } cut])
        {
            // Link costs use the map's standard run speed. A slower runner can still save time on a lift.
            walkCost = MathF.Max(cut.Length, model.Estimate(primary, r).Seconds * NavFilter.RunSpeed);
            // Only a faster lift justifies looking beyond the original search limit.
            ceiling = walkCost < routingCost ? walkCost + LeewayYalms(walkCost) : MathF.Max(ceiling, walkCost);
        }

        // On the ground: a link may be the only way, the way round a spot the walk failed at again and again, quicker than
        // the walk, or nearly as quick (a link costs at least its ride's time). The first three are searched whatever the
        // time, as before the route choice: dropped, the first trip in a zone with cosmoliners or a town's aethernet would
        // walk the long way. A link only nearly as quick may be the calmer way: an extra candidate, searched only while the
        // plan's time allows (in exact mode always, so the plan doesn't depend on the CPU's speed). Beside a walk that works the
        // search is asked without the walk, so its best way with links comes back even when the walk is a little quicker.
        var viaLinks = false;
        var required = !onFoot || crossesRepeatedSpot;
        // Keep a lift on the new boundary only if it was inside the original search.
        if (links is { Count: > 0 } && Cheapest(links, linkCost) is var cheapest
            && (required || (walkCost < routingCost ? cheapest <= ceiling : cheapest < ceiling)))
        {
            var direct = new LinkWalkAnswer(onFoot && required ? new LinkWalk(corners, length)
                { RoutingCost = routingCost, CrossesRepeatedSpot = crossesRepeatedSpot } : null, passing);
            var walks = new MapWalks(maps, r.Rise);
            // LinkPlanner counts the actual walking distance, even when Sprint or Jog makes those
            // stretches faster. Once the ride alone qualifies, keep the original room for its walks.
            var limit = required ? float.PositiveInfinity : MathF.Max(originalCeiling, ceiling);
            var routed = required || cheapest < walkCost || variation.Exact
                ? await LinkPlanner.Plan(walks, r.From, r.To, r.Range, links, cancel, direct, limit, linkCost).ConfigureAwait(false)
                : await Extra(maps, ways, RouteKind.Links, budget => LinkPlanner.Plan(walks, r.From, r.To, r.Range, links, budget, direct, limit, linkCost), cancel).ConfigureAwait(false);
            // (Null: the extra search was dropped or failed, noted as such.)
            if (routed?.Route is { Links.Count: > 0 } route)
            {
                viaLinks = ways.Add(RouteKind.Links, ViaLinks(maps, r, route, note, turns)) == null;
            }
            else if (routed != null)
            {
                if (!onFoot && walks.GoalBehindGate) why = ClosedGate;
                passing |= routed.Passing;
            }
        }

        // A walk that still crosses a spot it failed at again and again is only the fallback to a way round it over links.
        if (primary != null) ways.Add(RouteKind.Ground, primary with { Note = note }, fallback: ridesOut || viaLinks && crossesRepeatedSpot);
        // A second way on the ground: not for a walk off a ledge or one across a spot it failed at again and again (its way round is
        // the links', or none), and only for a walk long enough to have another that bends (a straight walk crosses open ground: there
        // is no other way worth taking). A re-plan of a trip on its second way looks for that way through its point however short or
        // straight the plain way from here is, and waits for it as for the first way (two walks): dropped, the trip would switch sides.
        var keptGround = KeptPoint(variation, RouteKind.SecondGround);
        if (onFoot && drop < 0 && !ridesOut && !crossesRepeatedSpot && (keptGround != null || length >= SecondFrom && corners.Count > 2)
            && SecondWanted(variation, RouteKind.SecondGround))
        {
            var second = keptGround != null
                ? await SecondGround(maps, r, corners, keptGround, note, turns, cancel).ConfigureAwait(false)
                : await Extra(maps, ways, RouteKind.SecondGround, budget => SecondGround(maps, r, corners, null, note, turns, budget), cancel).ConfigureAwait(false);
            // (Null: the extra search was dropped or failed, noted as such.)
            if (second?.Plan != null) ways.Add(RouteKind.SecondGround, second.Plan);
            else if (second?.Continues == true) ways.KeepInstead = RouteKind.Ground;
            else if (second is { Why.Length: > 0 }) ways.Passed.Add($"{RouteChoice.Name(RouteKind.SecondGround)}: {second.Why}");
        }
        if (ways.Found.Count > 0) return null;
        // An NPC behind a counter can be reachable from the edge of the ground, outside the walk's
        // shortened range but inside the caller's interaction range. Walk to that edge only as a
        // last resort. Keep the original goal so the driver reports a short arrival and Travel
        // still checks whether the game actually lets the character interact from there.
        if (r.VariedEnd && !r.PreciseEnd && r.EndRange > r.Range && !passing
            && why != ClosedGate && ground.End == PathEnd.Unreachable && corners.Count >= 2
            && ground.CanTraverseLinks() && UpOnALedge(maps, ground, r.To) == null
            && Vector3.Distance(corners[^1], r.FloorHint ?? r.To) <= r.EndRange
            && (variation.BlockedEnd is not { } blocked || Vector3.Distance(corners[^1], blocked) >= EndSpot.AwayFromBlocked))
            return ways.Add(RouteKind.Ground, PrimaryWalk());
        return MapFailure(failure ?? L($"No way there: {why}."), passing, goalSide)
            with { StartBlocked = !passing && !goalSide, GoalOffGround = ground.End == PathEnd.GoalOffMesh };

        TripPlan PrimaryWalk()
        {
            var plain = Walked(r, corners, drop, downCrossings, ground, length, stuck, note, turns);
            var way = WalkShortcuts.Apply(maps, plain, RouteKind.Ground, EndSpot.CanVary(r, plain, variation), variation, cancel,
                rideSpeed: r.Mounted || plain.MountFirst ? model.RideSpeed : null);
            if (ReferenceEquals(way, plain) || ways.Exits?.Entered(way.Legs) != null) return plain;
            var leg = way.Legs[0];
            var mount = ShouldMount(r, leg.Length);
            return way with { MountFirst = mount, Legs = [leg with { Turn = turns.Ground(r.Mounted || mount) }] };
        }
    }

    private static string WalkLeadsOut => L("the way there leads out of the zone");

    private static bool ShouldMount(TripRequest r, float length) => r.MayMount && !r.Mounted && length >= RideFrom;

    /// <summary>
    /// The walk (ridden when it is far) as legs: split at its crossings, or walking off a ledge at its edge (one leg, whose
    /// edge, walk-overs (<paramref name="downCrossings"/>) and exact end are kept as they are).
    /// </summary>
    private static TripPlan Walked(TripRequest r, IReadOnlyList<Vector3> corners, int drop, IReadOnlyList<GroundCrossing> downCrossings, GroundPath ground,
        float length, float stuck, string note, Turns turns)
    {
        var legs = new List<TripLeg>();
        var mountFirst = ShouldMount(r, length);
        if (drop >= 0)
        {
            var pinned = new HashSet<int>(Pinned(corners.Count, downCrossings, r, leadIn: false)) { drop - 1, drop, drop + 1 };
            legs.Add(new TripLeg(LegKind.Walk, corners, Drop: drop) { Pinned = pinned });
        }
        else AddGround(legs, corners, ground.Links, r, turns.Ground(r.Mounted || mountFirst));
        return new TripPlan(legs, mountFirst, note, null) { StuckYalms = stuck };
    }

    /// <summary>A second way is looked for only beside a first way at least this long (starting value: a shorter one has none worth taking).</summary>
    internal const float SecondFrom = 40f;
    /// <summary>
    /// A via point on the ground, or a flight's waypoint, lies this share of the first way's length to one side of its middle (within
    /// the bounds below, in yalms): far enough to clear the first way's corridor (<see cref="RouteOverlap.Within"/>, its wall
    /// offsets). Starting values.
    /// </summary>
    internal const float AsideShare = 0.15f, GroundAsideLeast = 8f, GroundAsideMost = 40f, AirAsideLeast = 12f, AirAsideMost = 60f;
    /// <summary>A via point on the ground keeps at least this far off the edge of walkable ground.</summary>
    private const float ViaClearance = 1f;

    /// <summary>
    /// Whether a second way of <paramref name="kind"/> is looked for: only where it may be taken. Not in exact mode (a second
    /// way is the longer: skipped to save the time), not on a re-plan after getting stuck (the best), not when the trip
    /// keeps another kind (<see cref="TripVariation.Keep"/>: a trip that took the second way keeps it, where it still exists).
    /// </summary>
    private static bool SecondWanted(TripVariation variation, RouteKind kind)
        => !variation.Exact && !variation.TakeBest && (variation.Keep == null || variation.Keep == kind);

    /// <summary>The point a re-plan's kept second way of <paramref name="kind"/> goes through (<see cref="TripVariation.Through"/>), or null.</summary>
    private static Vector3? KeptPoint(TripVariation variation, RouteKind kind) => variation.Keep == kind ? variation.Through : null;

    /// <summary>
    /// A second way found, or why there is none in a few words for the log (empty: nothing worth saying); <paramref name="Continues"/>: on a
    /// re-plan keeping the second way, the plain way is now that same way.
    /// </summary>
    private sealed record Second(TripPlan? Plan, string Why, bool Continues = false);

    /// <summary>
    /// On a re-plan keeping the second way, the way through its point (<see cref="TripVariation.Through"/>) against the plain way from here:
    /// the plain way is the same way now (the second's own continuation) where the two run together; otherwise the way through the point is
    /// the second way still ahead. Whether the point is already behind is the trip's to say (it knows how far along the way it has come,
    /// <see cref="Trip.Variation"/>): measured flat against the goal, a way bending round in a U would count its point passed too early.
    /// </summary>
    private static bool PlainContinues(IReadOnlyList<Vector3> plain, IReadOnlyList<Vector3> viaPoint, float within)
        => RouteOverlap.Shared(plain, viaPoint, within) > RouteOverlap.MostShared;

    /// <summary>
    /// A second way on the ground, really another than the first (<paramref name="first"/>'s corners; <see cref="RouteOverlap"/>): the map's
    /// walk keeping away from the first's line (<see cref="ITripMaps.WalkAvoiding"/>); where that won't do, through a via point to one side
    /// of the first's middle (two walks joined), the shorter of those that work. Each is pulled straight first where the map shows a corner
    /// needless (<see cref="RouteJoin"/>), so a detour round nothing is the first way again, and must take no needless swing either: its
    /// middle stretch must be about as short as the map's own walk between its ends (<see cref="SwingsWide"/>), so a way past the same
    /// corner only wider is no second way. Whether it is quick and calm enough to be taken is the choice's (<see cref="RouteChoice"/>). None where the map
    /// can't search round a line.
    /// </summary>
    /// <param name="through">A re-plan keeping the second way: its point, the way through it the only one looked at.</param>
    private static async Task<Second> SecondGround(ITripMaps maps, TripRequest r, IReadOnlyList<Vector3> first, Vector3? through, string note, Turns turns,
        CancellationToken cancel)
    {
        if (through is { } kept)
        {
            var (way, stuckThere) = await ViaPoint(kept).ConfigureAwait(false);
            if (way == null) return new(null, "the way through its point no longer works");
            if (PlainContinues(first, way.Corners, RouteOverlap.Within)) return new(null, "", Continues: true);
            // The same checks as any second way's: it gets there, crosses no spot the trip failed at again and again, and doesn't end
            // up on a ledge over the goal.
            var (onFoot, _, _) = Judge(way, r.To, r.Range, maps, r.Rise);
            return onFoot && !way.CrossesRepeatedSpot
                ? new(Walked(r, way.Corners, -1, Array.Empty<GroundCrossing>(), way, way.Length, stuckThere, note, turns) with { Through = kept }, "")
                : new(null, "the way through its point no longer works");
        }
        var avoiding = await maps.WalkAvoiding(r.From, r.To, first, cancel).ConfigureAwait(false);
        if (avoiding.Value is not { } searched) return new(null, avoiding.IsReady ? "" : "the map round it isn't built yet");
        var why = "";
        var length = Length(first);
        var stuckOn = StuckYalms(searched.RoutingCost, searched.Corners, searched.Length, searched.Links);
        if (searched.Corners.Count >= 2 && Straightened(maps, searched) is var pulled && await Usable(pulled, stuckOn).ConfigureAwait(false) is { } found)
            return new(found with { Through = At(pulled.Corners, pulled.Length / 2) }, "");

        if (At(first, length / 2) is not { } middle) return new(null, why);
        var across = Aside(first, length);
        var aside = Math.Clamp(AsideShare * length, GroundAsideLeast, GroundAsideMost);
        TripPlan? best = null;
        var bestLength = float.MaxValue;
        foreach (var distance in (float[])[aside, 2 * aside])
            foreach (var side in (float[])[1f, -1f])
            {
                cancel.ThrowIfCancellationRequested();
                if (maps.WallDistance(middle + across * (side * distance), ViaClearance) is not { } room || room.Distance < ViaClearance - 0.01f) continue;
                var (joined, stuck) = await ViaPoint(room.At).ConfigureAwait(false);
                if (joined == null || joined.Length >= bestLength) continue;
                if (await Usable(joined, stuck).ConfigureAwait(false) is not { } plan) continue;
                (best, bestLength) = (plan with { Through = room.At }, joined.Length);
            }
        return new(best, best == null ? (why.Length > 0 ? why : "no other way found") : "");

        // The walk through a point: there, then on to the goal, joined and pulled straight; with the stuck spots' cost of both.
        async Task<(GroundPath? Way, float Stuck)> ViaPoint(Vector3 via)
        {
            var toVia = await maps.Walk(r.From, via, cancel).ConfigureAwait(false);
            if (!toVia.IsReady || toVia.Value is not { End: PathEnd.Complete, Corners.Count: >= 2 } a || !a.CanTraverseLinks()) return (null, 0);
            var onward = await maps.Walk(a.Corners[^1], r.To, cancel).ConfigureAwait(false);
            if (!onward.IsReady || onward.Value is not { Corners.Count: >= 2 } b) return (null, 0);
            var stuck = StuckYalms(a.RoutingCost, a.Corners, a.Length, a.Links) + StuckYalms(b.RoutingCost, b.Corners, b.Length, b.Links);
            return (Straightened(maps, Joined(a, b)), stuck);
        }

        async Task<TripPlan?> Usable(GroundPath path, float stuck)
        {
            var (onFoot, _, _) = Judge(path, r.To, r.Range, maps, r.Rise);
            if (!onFoot || path.CrossesRepeatedSpot)
            {
                why = "its way doesn't get there";
                return null;
            }
            var shared = RouteOverlap.Shared(first, path.Corners);
            if (shared > RouteOverlap.MostShared)
            {
                why = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"shares {shared * 100:0} % with the first");
                return null;
            }
            if (await SwingsWide(maps, path.Corners, length, cancel).ConfigureAwait(false))
            {
                why = "it only swings wide of the first";
                return null;
            }
            return Walked(r, path.Corners, -1, Array.Empty<GroundCrossing>(), path, path.Length, stuck, note, turns);
        }
    }

    /// <summary>
    /// A second way's middle stretch is judged over this share of the first way's length either side of its middle (within the bounds, in
    /// yalms), and swings wide when it is longer than the map's own walk between the stretch's ends by more than <see cref="SwingShare"/> and
    /// <see cref="SwingSpare"/> (starting values).
    /// </summary>
    internal const float SwingReachShare = 0.2f, SwingReachLeast = 5f, SwingReachMost = 30f, SwingShare = 0.1f, SwingSpare = 1f;

    /// <summary>
    /// Whether a second way swings wide for nothing round its middle (the local-optimality test of alternative routes): the stretch from a
    /// point some way before its middle to one some way after it is clearly longer than the map's own walk between those two points, so a
    /// player would have cut it (a way past the first's corner, only wider). A way round the other side of an obstacle is the shortest way
    /// between such points and passes. A walk the map doesn't answer counts as a swing (no second way, rather than a doubtful one).
    /// </summary>
    private static async Task<bool> SwingsWide(ITripMaps maps, IReadOnlyList<Vector3> way, float firstLength, CancellationToken cancel)
    {
        var length = Length(way);
        var reach = MathF.Min(Math.Clamp(SwingReachShare * firstLength, SwingReachLeast, SwingReachMost), length / 2);
        if (At(way, length / 2 - reach) is not { } from || At(way, length / 2 + reach) is not { } to) return true;
        var walk = await maps.Walk(from, to, cancel).ConfigureAwait(false);
        if (!walk.IsReady || walk.Value is not { End: PathEnd.Complete, Corners.Count: >= 2 } shortest) return true;
        return 2 * reach > shortest.Length * (1 + SwingShare) + SwingSpare;
    }

    /// <summary>Two walks joined at the first's end (a via point); the second's crossings follow to their corners in the joined walk.</summary>
    private static GroundPath Joined(GroundPath a, GroundPath b)
    {
        var points = new List<Vector3>(a.Corners.Count + b.Corners.Count);
        points.AddRange(a.Corners);
        var skip = Vector3.DistanceSquared(a.Corners[^1], b.Corners[0]) < 0.0025f ? 1 : 0;
        var offset = points.Count - skip;
        for (var i = skip; i < b.Corners.Count; i++) points.Add(b.Corners[i]);
        var crossings = new List<GroundCrossing>(a.Links);
        foreach (var c in b.Links) crossings.Add(c with { Corner = c.Corner + offset });
        return new GroundPath(b.End, points, b.Needed, a.Polygons + b.Polygons, links: crossings)
            { CrossesRepeatedSpot = a.CrossesRepeatedSpot || b.CrossesRepeatedSpot };
    }

    /// <summary>
    /// A second way on the ground with its needless corners left out where the map shows the way past them walkable
    /// (<see cref="RouteJoin"/>); every crossing's corners and the corner leading up to it stay, and its index follows.
    /// </summary>
    private static GroundPath Straightened(ITripMaps maps, GroundPath path)
    {
        var keep = new HashSet<int>();
        foreach (var c in path.Links)
            for (var i = c.Corner - 1; i <= c.Corner + 1; i++) keep.Add(i);
        var (points, index) = RouteJoin.Straighten(path.Corners, keep, maps.GroundTurnClear);
        if (points.Count == path.Corners.Count) return path;
        var links = new List<GroundCrossing>(path.Links.Count);
        foreach (var c in path.Links) links.Add(c with { Corner = index[c.Corner] });
        return new GroundPath(path.End, points, path.Needed, path.Polygons, path.Searched, links) { CrossesRepeatedSpot = path.CrossesRepeatedSpot };
    }

    /// <summary>The way across <paramref name="line"/> at its middle, to its left (flat, of length 1).</summary>
    private static Vector3 Aside(IReadOnlyList<Vector3> line, float length)
    {
        var ahead = (At(line, MathF.Min(length, length / 2 + 5)) ?? line[^1]) - (At(line, MathF.Max(0, length / 2 - 5)) ?? line[0]);
        ahead.Y = 0;
        if (ahead.LengthSquared() < 1e-4f) ahead = new Vector3(line[^1].X - line[0].X, 0, line[^1].Z - line[0].Z);
        if (ahead.LengthSquared() < 1e-4f) ahead = Vector3.UnitZ;
        ahead = Vector3.Normalize(ahead);
        return new Vector3(-ahead.Z, 0, ahead.X);
    }

    /// <summary>
    /// The second flight as an extra candidate (<see cref="SecondFlight"/>), searched only after the first exists and while the plan's time
    /// allows; dropped, not waited for, when it runs out. Plain flights only (none that dive), at least <see cref="SecondFrom"/> long, and
    /// only where the first had to bend (a straight one crosses open air).
    /// </summary>
    private static async Task AddSecondFlight(ITripMaps maps, TripRequest r, Ways ways, FlightMade made, TripPlan first, CancellationToken cancel, Turns turns,
        TripVariation variation, TripTimeModel model)
    {
        // A straight flight found crosses open air: through any waypoint it would be pulled straight again (no other flight). A re-plan
        // of a trip on its second flight looks for it through its waypoint however short or straight the plain flight from here is, and
        // waits for it (two flight searches): dropped, the trip would switch sides.
        var through = KeptPoint(variation, RouteKind.SecondFlight);
        if (made.Mode != AirMode.Fly || through == null && (made.Path.Length < SecondFrom || made.Path.Points.Count <= 2) || !SecondWanted(variation, RouteKind.SecondFlight))
            return;
        var second = through != null
            ? await SecondFlight(maps, r, made, first, through, cancel, turns, variation, model).ConfigureAwait(false)
            : await Extra(maps, ways, RouteKind.SecondFlight, budget => SecondFlight(maps, r, made, first, null, budget, turns, variation, model), cancel).ConfigureAwait(false);
        // (Null: the extra search was dropped or failed, noted as such.)
        if (second?.Plan != null) ways.Add(RouteKind.SecondFlight, second.Plan);
        else if (second?.Continues == true) ways.KeepInstead = RouteKind.Flight;
        else if (second is { Why.Length: > 0 }) ways.Passed.Add($"{RouteChoice.Name(RouteKind.SecondFlight)}: {second.Why}");
    }

    /// <summary>
    /// A second flight, really another than the first (<see cref="RouteOverlap"/>): through a waypoint to one side of the first flight's
    /// middle (left, then right, a share of its length out: <see cref="AsideShare"/>), put in the free air there; two flight searches joined
    /// (from the same take-off, its ramp turned towards the waypoint where one fits), its needless corners pulled straight, the whole
    /// line checked clear (<see cref="ITripMaps.AirPathClear"/>). The shorter of the sides that work, landing as the first would (its
    /// landing found as any flight's: <see cref="Finish"/>). In open air the waypoint is pulled away and the flight is the first again:
    /// a second flight exists only where the first had to go round something.
    /// </summary>
    /// <param name="through">A re-plan keeping the second flight: its waypoint, the flight through it the only one looked at.</param>
    private static async Task<Second> SecondFlight(ITripMaps maps, TripRequest r, FlightMade made, TripPlan first, Vector3? through, CancellationToken cancel,
        Turns turns, TripVariation variation, TripTimeModel model)
    {
        if (first.Legs.Count == 0 || first.Legs[0].Kind != LegKind.Fly) return new(null, "");
        var line = first.Legs[0].Points;
        var flown = made.Path.Points.Select(p => p.Position).ToList();
        var length = Length(flown);
        if (At(flown, length / 2) is not { } middle) return new(null, "");
        var across = Aside(flown, length);
        var aside = Math.Clamp(AsideShare * length, AirAsideLeast, AirAsideMost);
        var why = through == null ? "no other flight found" : "the flight through its waypoint no longer works";
        (AirPath Path, Departure TakeOff, float Length, Vector3 Waypoint)? best = null;
        IEnumerable<Vector3?> waypoints = through is { } kept
            ? [kept]
            : ((float[])[1f, -1f]).Select(side => maps.AirNear(middle + across * (side * aside), AirMode.Fly, made.Start));
        foreach (var free in waypoints)
        {
            cancel.ThrowIfCancellationRequested();
            if (free is not { } waypoint) continue;
            var (toWaypoint, takeOff) = TakeOffTowards(maps, r, made.Start, waypoint, model, variation, cancel);
            toWaypoint ??= maps.Fly(made.Start, waypoint, AirMode.Fly, cancel);
            if (!toWaypoint.Complete) continue;
            var onward = maps.Fly(toWaypoint.Points[^1].Position, made.End, AirMode.Fly, cancel);
            if (!onward.Complete || toWaypoint.Points.Any(p => p.Medium != AirMedium.Air) || onward.Points.Any(p => p.Medium != AirMedium.Air)) continue;
            var points = toWaypoint.Points.Select(p => p.Position).ToList();
            points.AddRange(onward.Points.Skip(1).Select(p => p.Position));
            var (pulled, _) = RouteJoin.Straighten(points, new HashSet<int>(), maps.AirTurnClear);
            pulled = Straighter(maps, r, pulled, takeOff);
            if (pulled.Count < 2 || !maps.AirPathClear(pulled)) continue;
            if (through != null && PlainContinues(line, [.. takeOff.Corners, .. pulled], RouteOverlap.AirWithin))
                return new(null, "", Continues: true);
            var shared = RouteOverlap.Shared(line, [.. takeOff.Corners, .. pulled], RouteOverlap.AirWithin);
            if (shared > RouteOverlap.MostShared)
            {
                why = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"shares {shared * 100:0} % with the first");
                continue;
            }
            // Round the same side as the first, only wider, is the same pass: a second flight passes the other side of what the first
            // goes round (or inside it). Not asked of a kept second flight (its side was settled when it was first taken).
            if (through == null && WiderOnTheSameSide(flown, pulled, made.Start, made.End))
            {
                why = "it only passes wider on the first's side";
                continue;
            }
            var pulledLength = Length(pulled);
            if (best is { } shorter && shorter.Length <= pulledLength) continue;
            var path = new AirPath(AirEnd.Complete, AirReason.None, pulled.Select(p => new AirPoint(p, AirMedium.Air)).ToList(), pulledLength,
                toWaypoint.Settled + onward.Settled);
            best = (path, takeOff, pulledLength, waypoint);
        }
        if (best is not { } chosen) return new(null, why);
        var (plan, _) = await Finish(maps, r, chosen.Path, AirMode.Fly, made.Ground, cancel, turns, variation, chosen.TakeOff, keepSide: true).ConfigureAwait(false);
        return plan is { Failure: null } ? new(plan with { Through = chosen.Waypoint }, "") : new(null, "its landing didn't work out");
    }

    /// <summary>
    /// The shipped fixes' and learned stuck spots' cost along a walk, in yalms: its routing cost over its length, less what
    /// its jumps and drops cost the search (their risk is counted on its own, <see cref="RouteRisk"/>).
    /// </summary>
    private static float StuckYalms(float routingCost, IReadOnlyList<Vector3> points, float length, IReadOnlyList<GroundCrossing> crossings)
    {
        var extra = routingCost - length;
        foreach (var crossing in crossings)
        {
            if (crossing.Kind is not { } kind || crossing.Corner < 0 || crossing.Corner >= points.Count - 1) continue;
            var across = Vector3.Distance(points[crossing.Corner], points[crossing.Corner + 1]);
            extra -= NavFilter.LinkCost(kind, across) - across;
        }
        return MathF.Max(0, extra);
    }

    /// <summary>
    /// A drop walked off at most this high: the drops measured in game were 0.65 to 2.42 yalms, all without harm
    /// (.scratch/research/nav-stage4/probe/findings.md, 1).
    /// </summary>
    public const float MaxDrop = 2.4f;
    /// <summary>Walking off a ledge lands at most this far out from its edge (1.8 measured for a 1.6-yalm drop).</summary>
    private const float DropOut = 2.5f;
    /// <summary>Only a roof or ledge whose edge is this near the goal counts as one beside it.</summary>
    private const float DropBeside = 10f;
    /// <summary>
    /// At least this high over the goal's ground beside it (or over the map's ground where the walk starts) is up on a
    /// roof or a ledge; a lower step between two pieces of ground is no ledge to walk off.
    /// </summary>
    private const float LedgeAbove = 1f;

    /// <summary>
    /// Standing on a roof or a ledge beside the goal, not joined on foot to the goal's ground: either above the map's
    /// ground where the walk starts (a roof too small or steep for the map, whose walk starts on the ground under it),
    /// or on ground of its own whose walk ends at its edge. From there (the character, or the walk's end) the goal's
    /// ground nearest, found by a walk out from the goal: a drop of at most <see cref="MaxDrop"/> onto it is walked off,
    /// then on to the goal (the ground below is the goal's own: the walk out from the goal ends on it). Otherwise the
    /// plain reason. The walk, the index of its corner at the edge, and the reason: walk and reason null when the
    /// character isn't on a roof or ledge beside it. Whether the edge is open (no railing, no gap under it) the game's
    /// collision tells: the navigator asks it before walking off, and plans again with <see cref="TripRequest.WalkOff"/>
    /// false when it isn't, or when walking off there went wrong before on the trip.
    /// </summary>
    private static async Task<(IReadOnlyList<Vector3>? Walk, int Edge, string? Why, float Penalty, bool CrossesRepeatedSpot, IReadOnlyList<GroundCrossing> Crossings,
        bool Joined)> OffTheEdge(
        ITripMaps maps, TripRequest r, GroundPath ground, CancellationToken cancel)
    {
        IReadOnlyList<GroundCrossing> none = Array.Empty<GroundCrossing>();
        if (!ground.CanWalkLinks()) return (null, -1, null, 0, false, none, false);
        IReadOnlyList<Vector3> toEdge;
        if (AboveTheMap(r, ground)) toEdge = new[] { r.From };
        else if (ground.End == PathEnd.Unreachable && ground.Corners.Count > 0) toEdge = ground.Corners;
        else return (null, -1, null, 0, false, none, false);
        var edge = toEdge[^1];
        if (Flat(edge, r.To) > DropBeside) return (null, -1, null, 0, false, none, false);
        var fromGoal = await maps.WalkOnFloor(r.To, edge, cancel).ConfigureAwait(false);
        if (!fromGoal.IsReady || fromGoal.Value is not { End: PathEnd.Complete or PathEnd.Unreachable, Corners.Count: > 0 } up || !up.CanWalkLinks())
            return (null, -1, null, 0, false, none, false);
        var below = up.Corners[^1];
        var drop = edge.Y - below.Y;
        if (drop < LedgeAbove) return (null, -1, null, 0, false, none, false);
        var side = Flat(edge, r.To);
        var maxDrop = MaxDrop;
        if (Flat(edge, below) > DropOut) return (null, -1, L($"the character is on a roof or ledge {side:0} yalms beside it, not joined on foot to its ground, with no way down"), 0, false, none, false);
        if (drop > MaxDrop) return (null, -1, L($"the character is on a roof or ledge {side:0} yalms beside it, not joined on foot to its ground, with no way down (a {drop:0.0}-yalm drop; more than {maxDrop:0.0} isn't walked off)"), 0, false, none, false);
        if (r is { WalkOff: false, WalkOffMissed: true }) return (null, -1, L($"the character is on a roof or ledge {side:0} yalms beside it, not joined on foot to its ground, with no way down"), 0, false, none, false);
        if (!r.WalkOff) return (null, -1, L($"the character is on a roof or ledge {side:0} yalms beside it, not joined on foot to its ground, with no way down (its edge isn't open: a railing or a wall, or a gap under it)"), 0, false, none, false);
        // The outward search located the landing. The way back can differ because links and stuck spots have a direction.
        var onward = await maps.WalkOnFloor(below, r.To, cancel).ConfigureAwait(false);
        if (!onward.IsReady || onward.Value is not { Corners.Count: > 0 } street || !street.CanWalkLinks() || !Judge(street, r.To, r.Range, maps, r.Rise).OnFoot
            || Vector3.Distance(street.Corners[0], below) > GroundLink.Reach)
            return (null, -1, L($"the character is on a roof or ledge {side:0} yalms beside it, not joined on foot to its ground, with no walk from the landing to the goal"), 0, false, none, false);
        var walk = new List<Vector3>(toEdge.Count + street.Corners.Count);
        walk.AddRange(toEdge);
        walk.AddRange(street.Corners);
        var penalty = street.RoutingCost - street.Length + (toEdge == ground.Corners ? ground.RoutingCost - ground.Length : 0f);
        var crossed = street.CrossesRepeatedSpot || toEdge == ground.Corners && ground.CrossesRepeatedSpot;
        // The walk-overs on the way, at their corners in the joined walk.
        var crossings = new List<GroundCrossing>();
        if (toEdge == ground.Corners) crossings.AddRange(ground.Links);
        foreach (var c in street.Links) crossings.Add(c with { Corner = c.Corner + toEdge.Count });
        // Whether the walk on the street gets right to the goal's floor (for keeping a flight that failed only for a map still being built).
        return (walk, toEdge.Count - 1, null, penalty, crossed, crossings, JoinedAtGoal(street, r, maps));
    }

    /// <summary>The character stands where the map has no ground, or well above the ground its walk starts on.</summary>
    private static bool AboveTheMap(TripRequest r, GroundPath ground)
        => ground.End == PathEnd.StartOffMesh || ground.Corners.Count > 0 && r.From.Y - ground.Corners[0].Y > LedgeAbove;

    /// <summary>
    /// A way that doesn't reach the goal's floor and ends beside it, more than <see cref="GroundPath.BesideAbove"/> above it, on a
    /// small island of its own: a roof or a ledge over the goal, from where the game doesn't let one talk. The plain
    /// reason, or null (an end on the wide ground round a goal in a hollow still counts as there).
    /// </summary>
    private static string? UpOnALedge(ITripMaps maps, GroundPath ground, Vector3 goal, Vector3? holder = null)
    {
        if (ground.Corners.Count == 0 || ground.End != PathEnd.Unreachable && holder == null) return null;
        var end = ground.Corners[^1];
        // Even a complete walk to a substitute must reach the actual holder below it.
        var above = end.Y - (holder?.Y ?? goal.Y);
        if (ground.End == PathEnd.Unreachable) above = MathF.Max(above, end.Y - goal.Y);
        if (above <= GroundPath.BesideAbove || maps.SmallIsland(end) != true) return null;
        return L($"the way ends on a roof or ledge {above:0} yalms above it");
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>A flight bending less than this far to one side of the straight line at its middle goes straight there (starting value).</summary>
    internal const float BendsFrom = 1f;

    /// <summary>
    /// Whether <paramref name="second"/> passes the same side of the straight line from <paramref name="from"/> to <paramref name="to"/> as
    /// <paramref name="first"/> bends to, and at least as far out, at their middles (flat): the same pass round the same thing, only wider.
    /// A first flight with no bend at its middle has no side.
    /// </summary>
    internal static bool WiderOnTheSameSide(IReadOnlyList<Vector3> first, IReadOnlyList<Vector3> second, Vector3 from, Vector3 to)
    {
        var a = Across(first, from, to);
        var b = Across(second, from, to);
        return MathF.Abs(a) >= BendsFrom && MathF.Sign(a) == MathF.Sign(b) && MathF.Abs(b) >= MathF.Abs(a);

        // How far the line's middle lies to the left (+) or right (-) of the straight line, flat.
        static float Across(IReadOnlyList<Vector3> line, Vector3 from, Vector3 to)
        {
            var ahead = new Vector2(to.X - from.X, to.Z - from.Z);
            if (ahead.LengthSquared() < 1e-4f || At(line, Length(line) / 2) is not { } middle) return 0;
            ahead = Vector2.Normalize(ahead);
            return Vector2.Dot(new Vector2(middle.X - from.X, middle.Z - from.Z), new Vector2(-ahead.Y, ahead.X));
        }
    }

    private static float Length(IReadOnlyList<Vector3> points)
    {
        var sum = 0f;
        for (var i = 1; i < points.Count; i++) sum += Vector3.Distance(points[i - 1], points[i]);
        return sum;
    }

    /// <summary>A walk shorter than this before or after a link is left out (a leg ends within 0.8 of its end anyway).</summary>
    private const float NothingToWalk = 1f;

    // A ride can pass several short steps before a replacement path arrives.
    // Join only the step the follower would actually steer along, never an
    // arbitrary later segment of a route which crosses back over itself.
    internal static bool CanJoinGroundRoute(TripPlan plan, Vector3 here)
    {
        if (plan.Failure != null || plan.Legs.Count == 0) return true;
        var first = plan.Legs[0];
        if (first.Kind == LegKind.Fly || first.Points.Count == 0) return true;
        if (first.Kind != LegKind.Walk || first.Points.Count == 1)
            return PathFollower.Near(here, first.Points[0], NothingToWalk, flying: false);

        return PathFollower.CanJoinWalk(first, here);
    }

    /// <summary>
    /// The ground between two activities, split exactly where the character must jump or walk off a ledge. A walk with no
    /// crossing at all and no exact end has its bends rounded into arcs of <paramref name="radius"/> (0: none) by the
    /// humanising pass (<see cref="HumanisingPass"/>), which also keeps every crossing's corners and an exact end's last stretch.
    /// </summary>
    /// <param name="leadIn">The walk leads up to a link's holder (a lift, a shard): its last corner before it is kept, like a door's run-up.</param>
    private static void AddGround(List<TripLeg> legs, IReadOnlyList<Vector3> points, IReadOnlyList<GroundCrossing> links, TripRequest request, float radius,
        bool leadIn = false)
    {
        // Even a walk-over has a specific pair of endpoints. Keep those routes and measured standing approaches intact.
        var turn = links.Count == 0 && !request.PreciseEnd ? radius : 0f;
        var pinned = Pinned(points.Count, links, request, leadIn);
        var start = 0;
        foreach (var crossing in links)
        {
            if (crossing.Kind is not (LinkKind.Jump or LinkKind.Drop or LinkKind.Door)) continue;
            var takeOff = crossing.Corner;
            if (start < takeOff) legs.Add(Walk(start, takeOff));
            var from = points[takeOff];
            var to = points[takeOff + 1];
            legs.Add(new TripLeg(LegKind.Crossing, [from, to], Crossing: new GroundLink(from, to, crossing.Kind.Value, false, crossing.Link)));
            start = takeOff + 1;
        }
        if (start == 0) legs.Add(new TripLeg(LegKind.Walk, points) { Turn = turn, Pinned = pinned });
        else if (start < points.Count - 1) legs.Add(Walk(start, points.Count - 1));

        TripLeg Walk(int first, int last)
        {
            var slice = new Vector3[last - first + 1];
            for (var i = 0; i < slice.Length; i++) slice[i] = points[first + i];
            var kept = new HashSet<int>();
            foreach (var p in pinned)
                if (p > first && p < last) kept.Add(p - first);
            return new TripLeg(LegKind.Walk, slice) { Turn = turn, Pinned = kept };
        }
    }

    /// <summary>
    /// The corners of a walk the humanising pass leaves where they are (by index): both ends of each crossing (a jump, a drop,
    /// a door or gate, a walk-over) and the corner leading up to it, so it is run up to as found; the corner starting the
    /// last stretch to an exact end, so a measured stand is approached as before; and, for a walk to a link's holder
    /// (<paramref name="leadIn"/>), the corner starting its last stretch, so the holder is approached as found.
    /// </summary>
    private static IReadOnlySet<int> Pinned(int count, IReadOnlyList<GroundCrossing> links, TripRequest request, bool leadIn)
    {
        var pinned = new HashSet<int>();
        foreach (var crossing in links)
            for (var i = crossing.Corner - 1; i <= crossing.Corner + 1; i++) pinned.Add(i);
        if (request.PreciseEnd || leadIn) pinned.Add(count - 2);
        return pinned;
    }

    /// <summary>
    /// The choice's leeway for a walk of this routing cost, in the same yalms on foot: a way over links dearer than the walk
    /// by more can never be taken, so it isn't searched for.
    /// </summary>
    private static float LeewayYalms(float routingCost) => RouteChoice.Leeway(routingCost / NavFilter.RunSpeed) * NavFilter.RunSpeed;

    /// <summary>The least a link costs: a walk no longer than this is never beaten by one.</summary>
    private static float Cheapest(IReadOnlyList<NavLink> links, Func<NavLink, float> cost)
    {
        var least = float.MaxValue;
        foreach (var l in links) least = MathF.Min(least, cost(l));
        return least;
    }

    /// <summary>A way over links as legs: each walk (left out when there's nothing to walk), each link; ridden when the first walk is far.</summary>
    private static TripPlan ViaLinks(ITripMaps maps, TripRequest r, LinkRoute route, string note, Turns turns)
    {
        // The legs are built once, their bends marked as to be rounded where they may be; whether the first walk is ridden is
        // decided on them, and the mark then becomes the radius at that speed (on the mount up to the first link, which it gets
        // off for, on foot after it).
        var built = new List<TripLeg>();
        var firstWalk = 0;
        for (var i = 0; i < route.Walks.Count; i++)
        {
            var w = route.Walks[i];
            if (w.Points.Count >= 2 && (w.Length >= NothingToWalk || w.Crossings.Count > 0))
                AddGround(built, w.Points, w.Crossings, r, radius: 1f, leadIn: i < route.Links.Count);
            if (i == 0) firstWalk = built.Count;
            if (i < route.Links.Count) built.Add(TripLeg.Taking(route.Links[i]));
        }
        var ride = Ridden(built);
        var legs = new List<TripLeg>(built.Count);
        for (var k = 0; k < built.Count; k++)
            legs.Add(built[k].Turn > 0 ? built[k] with { Turn = turns.Ground(k < firstWalk && (r.Mounted || ride)) } : built[k]);

        // Use the planned distance to the transport. If a crossing splits the approach, only its lead-in can be ridden.
        bool Ridden(List<TripLeg> found)
        {
            var firstWalk = route.Walks[0];
            var approachLength = firstWalk.Crossings.Count == 0 ? firstWalk.Length : found[0].Length;
            return found[0].Kind == LegKind.Walk && ShouldMount(r, approachLength);
        }

        var stuck = 0f;
        foreach (var w in route.Walks) stuck += StuckYalms(w.RoutingCost, w.Points, w.Length, w.Crossings);
        return new TripPlan(legs, ride, note, null) { StuckYalms = stuck };
    }

    /// <summary>The ground map's walks for the search over links, judged as the trip judges its own.</summary>
    internal sealed class MapWalks(ITripMaps maps, float rise) : ILinkWalks
    {
        public bool GoalBehindGate { get; private set; }

        public Task<LinkWalkAnswer> Walk(Vector3 from, Vector3 to, float range, CancellationToken cancel)
            => Approach(from, to, range, null, cancel);

        private async Task<LinkWalkAnswer> Approach(Vector3 from, Vector3 to, float range, NavLink? boarding, CancellationToken cancel)
        {
            var walk = await maps.Walk(from, to, cancel).ConfigureAwait(false);
            if (walk.Status != NavStatus.Ready || walk.Value is not { } ground) return new LinkWalkAnswer(null, walk.Status == NavStatus.NotReady);
            // A complete walk can end on a different deck. Only board directly over a lift
            // marker when the platform is still within reach of the holder.
            var onLift = false;
            if (boarding is { IsLift: true } && ground.Corners.Count > 0 && ground.End is PathEnd.Complete or PathEnd.Unreachable)
            {
                var end = ground.Corners[^1];
                if (MathF.Abs(end.Y - to.Y) > LinkPlanner.HolderReach) return default;
                onLift = Flat(end, to) <= 0.05f;
            }
            var (onFoot, reason, passing) = Judge(ground, to, range, maps, boarding == null ? rise : BesideRise,
                holder: boarding?.From, onLift: onLift);
            if (!onFoot && boarding == null && reason == ClosedGate) GoalBehindGate = true;
            if (!onFoot) return new LinkWalkAnswer(null, passing);
            return new LinkWalkAnswer(AsLinkWalk(ground, from), false);
        }

        /// <summary>
        /// The walk to an aetheryte holder the plain walk doesn't get to (a town's crystal: off the map over its wide base, or with the
        /// base's own top, a small island the plaza doesn't join, nearest it) goes to the character's ground right beside it, else to the
        /// map's stand-ins round it within <paramref name="standInReach"/> (<see cref="ITripMaps.StandIns"/>, nearest the character's side
        /// first), the first one the character gets to. With none of those, the plain walk counts when it ends within that reach and 5 yalms up or down (Kugane:
        /// the plaza's way ends 5 yalms across and 4 below the crystal). Any other holder as <see cref="Walk"/>.
        /// </summary>
        public async Task<LinkWalkAnswer> WalkToHolder(Vector3 from, NavLink link, float range, float standInReach, CancellationToken cancel)
        {
            var holder = link.From;
            var plain = await Approach(from, holder, range, link, cancel).ConfigureAwait(false);
            if (plain.Way != null || plain.Passing || standInReach <= GoalSnapAcross) return plain;
            var towards = new Vector2(from.X - holder.X, from.Z - holder.Z);
            var lean = towards.LengthSquared() > 1e-4f ? holder + new Vector3(towards.X, 0, towards.Y) * (StandInLean / towards.Length()) : holder;
            // Ground of the character's right beside it (the plain walk was aimed at the base's own top), else the stand-ins round it.
            IEnumerable<Vector3> spots = maps.JoinedGroundNear(holder, GoalSnapAcross, GoalSnapRise, from) is { } beside
                ? new[] { beside }
                : maps.StandIns(holder, standInReach, GoalSnapRise, from, lean, StandInTries);
            foreach (var at in spots)
            {
                var toStandIn = await maps.Walk(from, at, cancel).ConfigureAwait(false);
                if (toStandIn.Status == NavStatus.NotReady) return new LinkWalkAnswer(null, true);
                if (toStandIn.Value is not { } ground || !Judge(ground, at, Beside, maps, holder: holder).OnFoot) continue;
                return new LinkWalkAnswer(AsLinkWalk(ground, from), false);
            }
            var walk = await maps.Walk(from, holder, cancel).ConfigureAwait(false);
            if (walk.Value is { End: PathEnd.Unreachable, Corners.Count: >= 2 } short_
                && Judge(short_, holder, standInReach, maps, GoalSnapRise).OnFoot)
                return new LinkWalkAnswer(AsLinkWalk(short_, from), false);
            return plain;
        }

        private static LinkWalk AsLinkWalk(GroundPath ground, Vector3 from)
            => new(ground.Corners.Count >= 2 ? ground.Corners : new[] { from, from }, ground.Length)
                { RoutingCost = ground.RoutingCost, CrossesRepeatedSpot = ground.CrossesRepeatedSpot, Crossings = ground.Links };
    }

    /// <summary>Flying or diving already: fly on (with how the flight was made, for a second one), or come down where the character is and walk.</summary>
    private static async Task<(TripPlan Plan, FlightMade? Made)> FromTheAir(ITripMaps maps, TripRequest r, CancellationToken cancel, Turns turns, TripVariation variation,
        TripTimeModel model, ExitGuard? exits)
    {
        var flight = await maps.FlightReady(cancel).ConfigureAwait(false);
        if (flight == NavStatus.WardUnavailable) return (NotAnswered(flight, L("the ward")), null);
        var below = maps.GroundUnder(r.From, 200f);
        var whyNotFly = NoFlight(flight);
        string note;
        TripPlan? lastResort = null;
        if (flight == NavStatus.Ready)
        {
            var ground = below.Value is { } y ? new Vector3(r.From.X, y, r.From.Z) : r.From;
            var (flown, flightWhy, made) = await Flown(maps, r, ground, cancel, turns, variation, model, exits).ConfigureAwait(false);
            if (flown is { LastResort: true }) lastResort = flown;
            else if (flown != null) return (flown, flown.Failure == null ? made : null);
            whyNotFly = flightWhy;
            note = lastResort != null ? L("Taking the walking route because no flight to the goal was found.")
                : L($"No way through the air was found ({flightWhy}); landing here and going on the ground.");
        }
        else note = flight == NavStatus.NoFlightMap ? L("This zone's flight map couldn't be made; landing here and going on the ground.") : L($"Landing here: {NoFlight(flight)}.");
        var landed = await LandHere(maps, r, flight, below, whyNotFly, note, cancel, turns, variation).ConfigureAwait(false);
        return (lastResort != null && landed is { Failure: not null, Retryable: false } ? lastResort : landed, null);
    }

    /// <summary>In the air with no flight to the goal: down where the character is, and on foot from there.</summary>
    private static async Task<TripPlan> LandHere(ITripMaps maps, TripRequest r, NavStatus flight, NavAnswer<float?> below, string whyNotFly, string note,
        CancellationToken cancel, Turns turns, TripVariation variation)
    {
        // Straight down is beside a vista's plank, never on it.
        if (r.LandIn != null) return MapFailure(NoLandingInArea, flight == NavStatus.NotReady, goalSide: false);
        if (r.LandOnGoal) return MapFailure(L("No open air close enough over the spot to land right on it."), flight == NavStatus.NotReady, goalSide: false);
        if (!r.Diving && !below.IsReady) return NotAnswered(below.Status, L("the ground below you"));
        // Straight down is no landing where the game refused one this trip: bringing the mount down there again does nothing.
        if (below.Value is not { } floor || r.Diving || RefusedBefore(new Vector3(r.From.X, floor, r.From.Z), variation))
            return MapFailure(L($"Can't fly on or land here ({whyNotFly})."), flight == NavStatus.NotReady, goalSide: false);
        var landing = new Vector3(r.From.X, floor, r.From.Z);
        var down = new TripLeg(LegKind.Fly, new[] { r.From, landing + new Vector3(0, Hover, 0) }, AirMode.Fly, Land: true);
        var walk = await maps.Walk(landing, r.To, cancel).ConfigureAwait(false);
        if (walk.Status != NavStatus.Ready || walk.Value is not { } path) return NotAnswered(walk.Status, L("the ground"));
        var (onFoot, why, passing) = JudgeLandingWalk(path, r, maps);
        if (!onFoot) return MapFailure(L($"No way there: {why}, and it can't be flown ({whyNotFly})."), passing || flight == NavStatus.NotReady, GoalSide(path, maps));
        var legs = new List<TripLeg> { down };
        // Brought down, the character is still on its mount.
        AddGround(legs, path.Corners, path.Links, r, turns.Riding);
        return new TripPlan(legs, false, note, null);
    }

    /// <param name="ground">The character's ground (under it, when it is in the air): where a way on foot from the goal heads for.</param>
    /// <returns>The flight, or why there is none; and how it was made (for a second flight).</returns>
    private static async Task<(TripPlan? Plan, string Why, FlightMade? Made)> Flown(ITripMaps maps, TripRequest r, Vector3 ground, CancellationToken cancel, Turns turns,
        TripVariation variation, TripTimeModel model, ExitGuard? exits)
    {
        var found = await FlownAnywhere(maps, r, ground, cancel, turns, variation, model).ConfigureAwait(false);
        // A flight out of the zone counts as none: the ground is asked then.
        return found.Plan is { Failure: null } plan && exits?.Refuses(plan) == true ? (null, L("the flight there leads out of the zone"), null) : found;
    }

    private static async Task<(TripPlan? Plan, string Why, FlightMade? Made)> FlownAnywhere(ITripMaps maps, TripRequest r, Vector3 ground, CancellationToken cancel,
        Turns turns, TripVariation variation, TripTimeModel model)
    {
        // Spearfishing closes the last few yalms unmounted. A swimmer cannot fly over a gap in the water.
        var swimming = r.Diving && !r.Mounted && !r.MayMount;
        var mode = swimming ? AirMode.Dive : r.Diving ? AirMode.Either : AirMode.Fly;
        var lifted = r.InAir ? r.From : r.From + new Vector3(0, 1, 0);
        // The current medium is known when already diving. An air-only start on the far side of the
        // surface would skip the transition, even though the rest of the route may surface and fly.
        if (maps.Lift(lifted, r.Diving ? AirMode.Dive : mode) is not { } start)
            return (null, r.Diving ? L("there's no mapped water where you're diving") : L("there's no open air to take off into here"), null);
        if (mode == AirMode.Fly && !r.InAir) start = StraightLift(maps, r.From, r.To, start);
        if (r.LandIn is { } area)
        {
            var (into, flight) = FlownInto(maps, r, area, start, mode, ground, cancel, turns, variation, model);
            return (into, "", flight);
        }
        var goal = maps.AirNear(swimming ? r.To : r.To + Vector3.UnitY, mode, start);
        var surface = swimming && goal is { } water ? SurfaceGoal(maps, water, r) : null;
        if (swimming && surface == null && (goal == null || Vector3.Distance(goal.Value, r.To) > r.Range))
        {
            // A dry stand can be beyond the last water cell. Cross only a mapped surface
            // that joins a complete walk, never a floor snapped to the seabed or a pier above.
            foreach (var column in goal is { } near && near != start ? new[] { near, start } : new[] { start })
            {
                if (maps.DiveSurface(column) is not { } top) continue;
                var walk = await maps.WalkOnFloor(top, r.To, cancel).ConfigureAwait(false);
                if (!walk.IsReady || walk.Value?.End == PathEnd.NeedsTiles)
                    return (NotAnswered(walk.IsReady ? NavStatus.NotReady : walk.Status, L("the ground near the goal")), "", null);
                if (walk.Value is not { End: PathEnd.Complete, Corners.Count: > 1 } shore
                    || Vector3.Distance(shore.Corners[0], top) > 1f
                    || Vector3.Distance(shore.Corners[^1], r.To) > r.Range
                    || !JudgeLandingWalk(shore, r, maps).OnFoot
                    || maps.Fly(start, column, AirMode.Dive, cancel) is not { Complete: true } dive) continue;
                var legs = new List<TripLeg> { Along(dive, AirMode.Dive, null, turns, new Departure([r.From], null), top) };
                AddGround(legs, shore.Corners, shore.Links, r, turns.Running);
                return (new TripPlan(legs, false, "", null), "", null);
            }
            return (null, L("the flight map found no route"), null);
        }
        if (goal == null && !r.Diving)
        {
            // Under water: a dive may reach it.
            mode = AirMode.Either;
            goal = maps.AirNear(r.To + new Vector3(0, 1, 0), mode, start);
        }
        if (goal == null)
        {
            // In a tunnel or a cave: the ground joined on foot to the goal, out from it towards the character, until
            // there is open air over it (the way from the goal ends on the goal's own ground, joined or not).
            var fromGoal = await maps.WalkOnFloor(r.To, ground, cancel).ConfigureAwait(false);
            if (!fromGoal.IsReady || fromGoal.Value?.End == PathEnd.NeedsTiles)
                return (NotAnswered(fromGoal.IsReady ? NavStatus.NotReady : fromGoal.Status, L("the ground near the goal")), "", null);
            if (fromGoal.Value is { Corners.Count: > 1 } outward && outward.CanWalkLinks()) goal = Mouth(maps, outward.Corners, mode, start);
        }
        if (goal is not { } end) return (null, L("there's no open air near it that a flight reaches"), null);
        // From the ground: a forward take-off where its ramp fits, the flight searched from the ramp's end; else straight up.
        var (path, takeOff) = mode == AirMode.Fly ? TakeOffTowards(maps, r, start, end, model, variation, cancel) : (null, new Departure([r.From], null));
        path = Straighter(maps, r, path ?? maps.Fly(start, end, mode, cancel), takeOff);
        if (!path.Complete)
            return (null, path.Reason switch
            {
                AirReason.DifferentRegions => L("the air round it doesn't join the air here"),
                AirReason.SearchLimit => L("the flight search gave up"),
                _ => L("the flight map found no route"),
            }, null);
        if (swimming)
            return (new TripPlan([Along(path, mode, null, turns, takeOff, surface)], false, "", null), "", null);
        var (plan, why) = await Finish(maps, r, path, mode, ground, cancel, turns, variation, takeOff).ConfigureAwait(false);
        var found = (plan, why, new FlightMade(start, end, mode, ground, path));
        if (plan is not (null or { Failure: not null, Retryable: false, NeedsTiles: false, Unbuilt: false })) return found;
        // Nothing to land on for the goal: it may lie on the bed of a lake, a shallow one's with the air over it near enough to be tried first.
        if (mode == AirMode.Fly)
        {
            if (maps.AirNear(r.To + Vector3.UnitY, AirMode.Either, start) is not { } wet || Vector3.Distance(wet, r.To) >= Vector3.Distance(end, r.To)) return found;
            (mode, takeOff) = (AirMode.Either, new Departure([r.From], null));
            path = maps.Fly(start, wet, mode, cancel);
        }
        if (DiveOver(r, path, mode, turns, takeOff) is not { } dived) return found;
        // Free water over the goal's own spot: the goal is in it. Else there may be rock between them, and a walk that gets there is better.
        var over = path.Points[^1].Position;
        return (dived with { LastResort = maps.DiveSurface(new Vector3(r.To.X, over.Y, r.To.Z)) == null }, "", null);
    }

    /// <summary>
    /// How a flight from the ground towards <paramref name="toward"/> leaves (<see cref="ForwardTakeOff"/>): the forward take-off and the
    /// flight from its ramp's end where the ramp fits, the flight keeps heading on for its first yalms (<see cref="ForwardTakeOff.DoublesBack"/>)
    /// and the whole way adds no more than a few yalms over the straight-up take-off's (<see cref="ForwardTakeOff.AddsTooMuch"/>; the
    /// straight-up flight is searched for that only when the ramp's way is longer than the straight line from the free point over the
    /// character allows). Otherwise straight up: the flight searched from <paramref name="start"/> when it was searched already, else none
    /// (the caller searches it).
    /// </summary>
    private static (AirPath? Path, Departure TakeOff) TakeOffTowards(ITripMaps maps, TripRequest r, Vector3 start, Vector3 toward, TripTimeModel model,
        TripVariation variation, CancellationToken cancel)
    {
        var straight = new Departure([r.From], null);
        if (ForwardTakeOff.Plan(maps, r, start, toward, model, variation) is not var (corners, rampEnd, ramp)
            || maps.Fly(rampEnd, toward, AirMode.Fly, cancel) is not { Complete: true } fromRamp || ForwardTakeOff.DoublesBack(ramp, corners, fromRamp))
            return (null, straight);
        var forward = new Departure(corners, ramp);
        if (!ForwardTakeOff.AddsTooMuch(corners, rampEnd, fromRamp, r.From, start, Vector3.Distance(start, toward))) return (fromRamp, forward);
        var up = maps.Fly(start, toward, AirMode.Fly, cancel);
        return up.Complete && ForwardTakeOff.AddsTooMuch(corners, rampEnd, fromRamp, r.From, start, up.Length) ? (up, straight) : (fromRamp, forward);
    }

    /// <summary>The take-off lifts a mount this high before it flies on, at least and at most, in yalms (logged).</summary>
    private const float LiftLeast = 1.7f, LiftMost = 2.2f;
    /// <summary>A flight sets off straight up to a free point at most this high over the character, looked for in steps of half a yalm.</summary>
    private const float StraightLiftMost = 5f;

    /// <summary>
    /// Where a flight from the ground sets off: the free point nearest the character often lies beside them (something solid stands close by,
    /// as at most gathering points), and the mount would hop aside to it. Straight over the character instead, a little higher, where the map
    /// shows free air joined to that point, with room to come round in and nothing between it and the ground they stand on.
    /// </summary>
    private static Vector3 StraightLift(ITripMaps maps, Vector3 from, Vector3 to, Vector3 nearest)
    {
        if (Flat(nearest, from) < 0.5f) return nearest;
        for (var rise = 1f; rise <= StraightLiftMost; rise += 0.5f)
        {
            var over = from + rise * Vector3.UnitY;
            if (maps.AirNear(over, AirMode.Fly, nearest) is { } free && Vector3.Distance(free, over) < 0.05f
                && maps.GroundUnder(over, rise + 1).Value is { } ground && MathF.Abs(ground - from.Y) < 1
                && AirSwing.SetsOffClear(over, to with { Y = over.Y }, maps.AirShortcutClear)) return over;
        }
        return nearest;
    }

    private static AirPath Straighter(ITripMaps maps, TripRequest r, AirPath path, Departure takeOff)
    {
        if (!path.Complete || path.Points.Count < 3 || path.Points.Any(p => p.Medium != AirMedium.Air)) return path;
        List<Vector3> found = [.. path.Points.Select(p => p.Position)];
        var line = Straighter(maps, r, found, takeOff);
        if (ReferenceEquals(line, found)) return path;
        var straighter = new AirPath(AirEnd.Complete, AirReason.None, [.. line.Select(p => new AirPoint(p, AirMedium.Air))], Length(line), path.Settled);
        // A forward take-off never sets off one way to come back.
        return takeOff.Ramp is { } ramp && ForwardTakeOff.DoublesBack(ramp, takeOff.Corners, straighter) ? path : straighter;
    }

    /// <summary>A flight's line pulled straighter (<see cref="AirLine.Straighten"/>), also free from where the mount hangs after the take-off.</summary>
    private static IReadOnlyList<Vector3> Straighter(ITripMaps maps, TripRequest r, IReadOnlyList<Vector3> found, Departure takeOff)
    {
        // It flies on from its hang only past a start it hangs over; to one aside or higher it goes first.
        var hangs = !r.InAir && takeOff.Ramp == null && Flat(found[0], r.From) < 0.5f && found[0].Y < r.From.Y + LiftMost;
        return AirLine.Straighten(found, maps.AirShortcutClear, hangs
            ? next => maps.AirShortcutClear(r.From + LiftLeast * Vector3.UnitY, next) && maps.AirShortcutClear(r.From + LiftMost * Vector3.UnitY, next) : null);
    }

    /// <summary>How a flight was made: the free point it set off from, the free point it flew to, how, and the character's ground.</summary>
    private sealed record FlightMade(Vector3 Start, Vector3 End, AirMode Mode, Vector3 Ground, AirPath Path);

    /// <summary>
    /// How a flight leaves: the corners before the flight map's way (where the character is; with a forward take-off also the ground
    /// run's end and the lift-off) and the forward take-off's ramp (null: straight up, or from the air).
    /// </summary>
    private sealed record Departure(IReadOnlyList<Vector3> Corners, TakeOffRamp? Ramp);

    /// <summary>
    /// The flight along a path found, landing at <paramref name="landing"/> (null: it ends in the air), leaving as
    /// <paramref name="takeOff"/> says. Its bends are rounded by the humanising pass (<see cref="HumanisingPass"/>), which leaves
    /// its pinned corners as they are: the take-off's (the forward take-off's ground run, lift-off and ramp end, or the free point
    /// straight above the start) and the first flight direction after them, used to join a moving trip; the corner over the landing
    /// (its final hover is mandatory) and every corner where the flight goes into or out of water.
    /// </summary>
    private static TripLeg Along(AirPath path, AirMode mode, Vector3? landing, Turns turns, Departure takeOff, Vector3? surface = null)
    {
        var before = takeOff.Corners.Count;
        var points = new List<Vector3>(path.Points.Count + before + 1);
        points.AddRange(takeOff.Corners);
        foreach (var p in path.Points) points.Add(p.Position);
        if (landing is { } at) points.Add(at + new Vector3(0, Hover, 0));
        if (surface is { } top) points.Add(top);
        var pinned = new HashSet<int>();
        for (var i = 1; i < points.Count - 1; i++)
        {
            // points[i] is path.Points[j] (j below 0: a take-off corner).
            var j = i - before;
            if (j < 2 || j >= path.Points.Count - 1 || path.Points[j - 1].Medium != path.Points[j].Medium || path.Points[j].Medium != path.Points[j + 1].Medium)
                pinned.Add(i);
        }
        return new TripLeg(LegKind.Fly, points, mode, Land: landing.HasValue)
        {
            Turn = turns.Flying, Pinned = pinned, Ramp = takeOff.Ramp, Surface = surface.HasValue,
            FirstDirection = mode == AirMode.Fly && before == 1 && path.Points.Count > 2 ? points[2] : null,
        };
    }

    /// <summary>
    /// A flight that lands is followed by the walk from where it lands. It lands only on ground joined on foot to the
    /// goal's own: where the ground under the end of the flight isn't (a roof or a ledge beside the goal, an island of
    /// its own), it lands on the goal's own ground nearby instead (<see cref="OnTheGoalsGround"/>). Only when there is
    /// none (the goal's floor is shut in, behind a counter) does a walk's end beside the goal count, as on the ground.
    /// The ground under the end of the flight is where it comes down, straight ahead, unless that spot is better left
    /// (<see cref="LandingChoice.BetterLeft"/>) and another good one is near.
    /// </summary>
    /// <param name="ground">The character's ground (under it, when it is in the air): a way out from the goal heads for it.</param>
    /// <param name="keepSide">
    /// A second flight: a landing that needs a flight of its own is flown to from the flight's last corner, not searched from the start
    /// (which goes the first flight's way: <see cref="FlightTo"/>).
    /// </param>
    private static async Task<(TripPlan? Plan, string Why)> Finish(ITripMaps maps, TripRequest r, AirPath air, AirMode mode, Vector3 ground, CancellationToken cancel,
        Turns turns, TripVariation variation, Departure takeOff, bool keepSide = false)
    {
        using var timed = maps.CheckingLanding();
        var found = await FinishRoomy(maps, r, air, mode, ground, cancel, turns, variation, takeOff, keepSide).ConfigureAwait(false);
        // The saved refusals are a preference, never a reason to fail: with none of them kept, a trip they left without a plan is asked again.
        if (found.Plan is { Failure: null } || variation.RefusedKnown is not { Count: > 0 }) return found;
        var without = await FinishRoomy(maps, r, air, mode, ground, cancel, turns, variation with { RefusedKnown = null }, takeOff, keepSide).ConfigureAwait(false);
        return without.Plan is { Failure: null } ? without : found;
    }

    private static async Task<(TripPlan? Plan, string Why)> FinishRoomy(ITripMaps maps, TripRequest r, AirPath air, AirMode mode, Vector3 ground, CancellationToken cancel,
        Turns turns, TripVariation variation, Departure takeOff, bool keepSide)
    {
        // Good landings first. Where none is near, the roomy ones that are better left, and only where none of those works (or every one
        // near is overhung) the tight ones.
        var leave = !variation.Exact && !r.PreciseEnd && !r.ExactLanding ? r : null;
        var good = new LandingRule(tight: false, leave, clearBeside: true);
        var first = await FinishWith(maps, r, air, mode, ground, cancel, turns, variation, takeOff, good, keepSide).ConfigureAwait(false);
        if (good.MarkedBesideSeen && first.Plan is not { Failure: null })
        {
            good = new LandingRule(tight: false, leave);
            first = await FinishWith(maps, r, air, mode, ground, cancel, turns, variation, takeOff, good, keepSide).ConfigureAwait(false);
        }
        var roomy = good;
        if (good.LeftSeen && first.Plan is not { Failure: null })
        {
            roomy = new LandingRule(tight: false);
            first = await FinishWith(maps, r, air, mode, ground, cancel, turns, variation, takeOff, roomy, keepSide).ConfigureAwait(false);
        }
        if (!roomy.TooTightSeen || first.Plan is { Failure: null } or { Retryable: true }) return first;
        var tight = await FinishWith(maps, r, air, mode, ground, cancel, turns, variation, takeOff, new LandingRule(tight: true), keepSide).ConfigureAwait(false);
        return tight.Plan == null && first.Plan != null ? first : tight;
    }

    // Only the waterline itself is a surface destination. Never use a swim as a landing for a goal on shore.
    private static Vector3? SurfaceGoal(ITripMaps maps, Vector3 free, TripRequest request)
        => maps.DiveSurface(free) is { } top && MathF.Abs(top.Y - request.To.Y) <= 0.25f
            && Vector3.Distance(top, request.To) <= MathF.Min(request.Range, Beside) ? top : null;

    private static async Task<(TripPlan? Plan, string Why)> FinishWith(ITripMaps maps, TripRequest r, AirPath air, AirMode mode, Vector3 ground,
        CancellationToken cancel, Turns turns, TripVariation variation, Departure takeOff, LandingRule rule, bool keepSide)
    {
        var end = air.Points[^1];
        var miss = Vector3.Distance(end.Position, r.To);
        if (r.LandIn is { } area) return (InArea(maps, r, area, air, mode, turns, takeOff), NoLandingInArea);
        if (r.LandOnGoal)
        {
            // Only right on the goal: a landing beside a plank or an awning is the ground below it.
            return end.Medium == AirMedium.Air && Flat(end.Position, r.To) <= LandingAcross && end.Position.Y >= r.To.Y && end.Position.Y - r.To.Y <= LandDepth
                ? (new TripPlan(new[] { Along(air, mode, r.To, turns, takeOff) }, !r.Mounted, "", null), "")
                : (new TripPlan(Array.Empty<TripLeg>(), false, "", L("No open air close enough over the spot to land right on it.")), "");
        }
        TripPlan? direct = null;
        var below = end.Medium == AirMedium.Air ? maps.GroundUnder(end.Position, LandDepth) : new NavAnswer<float?>(NavStatus.Ready, null);
        if (!below.IsReady) return (NotAnswered(below.Status, L("the ground where the flight lands")), "");
        if (below.Value == null && end.Medium == AirMedium.Air && SurfaceGoal(maps, end.Position, r) is { } top)
            below = new NavAnswer<float?>(NavStatus.Ready, top.Y);
        var airborneGoal = below.Value == null;
        // The ground under the flight's end refused this trip: where the goal can be reached from the air, the flight may end there.
        var refusedBelow = below.Value is { } under && RefusedBefore(new Vector3(end.Position.X, under, end.Position.Z), variation);
        // Ground the mount can't be brought down on (overhung, or refused before) is no landing: one is looked for nearby instead.
        if (below.Value is { } floor && rule.Allows(maps, end.Position, new Vector3(end.Position.X, floor, end.Position.Z), variation))
        {
            var landing = new Vector3(end.Position.X, floor, end.Position.Z);
            var walk = await maps.Walk(landing, r.To, cancel).ConfigureAwait(false);
            if (!walk.IsReady || walk.Value is not { } path) return (NotAnswered(walk.Status, L("the ground where the flight lands")), "");
            direct = AfterLanding(maps, r, Along(air, mode, landing, turns, takeOff), landing, path, turns);
            if (path.End == PathEnd.NeedsTiles) direct = direct with { Unbuilt = true };
            if (path.End == PathEnd.NeedsTiles || JoinedAtGoal(path, r, maps)) return (direct, "");
            airborneGoal = path.End == PathEnd.GoalOffMesh && r.To.Y - floor > r.Rise;
        }
        // Water on the map keeps its margin over the bed, so a dive ends 2.5 to 3.6 yalms from a gathering point lying on it: as near as
        // the caller itself asks for is there. Only from above: water under a goal on a dock is not there.
        var reach = MathF.Max(r.Range, Beside);
        if (airborneGoal && miss <= reach)
            return (new TripPlan(new[] { Along(air, mode, null, turns, takeOff) }, !r.Mounted, "", null), "");
        if (airborneGoal && miss <= r.EndRange && DiveOver(r, air, mode, turns, takeOff) is { } dive) return (dive, "");

        // The nearest free air can be across a floor from the goal. Look for a landing joined to it on foot.
        var approach = await OnTheGoalsGround(maps, r, air, mode, ground, cancel, turns, variation, rule, takeOff, keepSide).ConfigureAwait(false);
        if (approach.Value is { } plan) return (plan, "");
        // A walk that only ends beside the goal is no better than a landing on its own ground that was left out: those are asked for next.
        if (rule.LeftSeen) return (null, "");
        if (!approach.IsReady && (direct == null || direct.Failure != null)) return (NotAnswered(approach.Status, L("the ground near the goal")), "");
        if (direct != null) return (direct, "");
        if (refusedBelow && miss <= MathF.Max(r.Range, Beside))
            return (new TripPlan(new[] { Along(air, mode, null, turns, takeOff) }, !r.Mounted, "", null), "");
        return (null, L($"the nearest open air is {miss:0.0} yalms away and no landing with a walk to the goal was found"));
    }

    /// <summary>
    /// A dive that ends in free water over a goal lying on the bed; null where that water is too far from it, or the caller wants the spot
    /// itself. Within the caller's range it stops where the free water ends. Beside a rock or over a steep bed that is higher still: the
    /// dive is then led on towards the goal, past the map's own margin and unchecked by it, until it is well inside the range.
    /// </summary>
    private static TripPlan? DiveOver(TripRequest r, AirPath air, AirMode mode, Turns turns, Departure takeOff)
    {
        if (!air.Complete || air.Points[^1] is not { Medium: AirMedium.Water } end || end.Position.Y < r.To.Y || r.LandsStrictly) return null;
        var miss = Vector3.Distance(end.Position, r.To);
        var leg = Along(air, mode, null, turns, takeOff);
        if (miss > MathF.Max(r.Range, Beside))
        {
            if (!r.VariedEnd || r.PreciseEnd || miss > MathF.Max(r.EndRange, DiveLedOn) || r.EndRange <= DiveInside) return null;
            // The trip is over within EndArrive of its last point: aimed that much nearer the goal, it stops at the free water, not above it.
            var stop = miss <= r.EndRange ? miss : r.EndRange - DiveInside;
            var last = r.To + (end.Position - r.To) * ((stop - Trip.EndArrive) / miss);
            leg = leg with { Points = miss <= r.EndRange ? [.. leg.Points.SkipLast(1), last] : [.. leg.Points, last] };
        }
        return new TripPlan(new[] { leg }, !r.Mounted, "", null);
    }

    /// <summary>A dive is led on past the map's free water to a goal no further from it than this, in yalms.</summary>
    private const float DiveLedOn = 6f;
    /// <summary>How far inside the caller's range a dive led on ends, in yalms.</summary>
    private const float DiveInside = 0.6f;

    private static TripPlan AfterLanding(ITripMaps maps, TripRequest r, TripLeg flight, Vector3 landing, GroundPath path, Turns turns)
    {
        var mount = !r.Mounted;
        var (onFoot, why, passing) = JudgeLandingWalk(path, r, maps);
        if (!onFoot) return MapFailure(L($"No way there: the flight lands {Vector3.Distance(landing, r.To):0} yalms from it, and from there {why}."), passing, GoalSide(path, startMaps: null))
            with { FlightOnlyRefusal = true };
        if (Joined(path, maps, r.To) && Near(landing, r.To, r.Range, r.Rise)) return new TripPlan(new[] { flight }, mount, "", null);
        var legs = new List<TripLeg> { flight };
        // Landed, the character is still on its mount.
        AddGround(legs, path.Corners, path.Links, r, turns.Riding);
        return new TripPlan(legs, mount, "", null) { StuckYalms = StuckYalms(path.RoutingCost, path.Corners, path.Length, path.Links) };
    }

    /// <summary>A walk on the ground that gets to the goal's own floor: complete, over no drop or jump of the map.</summary>
    private static bool Joined(GroundPath walk, ITripMaps maps, Vector3 goal)
        => walk.End == PathEnd.Complete && walk.CanWalkLinks() && !EndsAtGate(walk, maps, goal);

    private static bool JoinedAtGoal(GroundPath walk, TripRequest r, ITripMaps maps)
        => Joined(walk, maps, r.To) && walk.Corners.Count > 0 && Near(walk.Corners[^1], r.To, r.Range, r.Rise);

    private static (bool OnFoot, string Why, bool Passing) JudgeLandingWalk(GroundPath walk, TripRequest r, ITripMaps maps)
    {
        var result = Judge(walk, r.To, r.Range, maps, r.Rise);
        // A complete path can end beside a counter. A floor below a raised platform is too far down to use it.
        if (result.OnFoot && MathF.Abs(walk.Corners[^1].Y - r.To.Y) > r.Rise)
            return (false, L("the walk from the landing ends on a different floor"), false);
        return result;
    }

    /// <summary>A landing is looked for on the goal's ground this far out from the goal first, then every <see cref="MouthStep"/> to <see cref="MouthReach"/>.</summary>
    private static readonly float[] NearLandings = { 0f, 1.5f, 3f, 4.5f };
    /// <summary>The ground under a landing's free air must be this near the height of the goal's ground there.</summary>
    private const float SameLevel = 1f;
    /// <summary>A landing's free air lies at most this far across from the point of the goal's ground it is for.</summary>
    internal const float LandingAcross = 4f;
    /// <summary>At most this many landings on the goal's ground are checked with a walk.</summary>
    internal const int LandingChecks = 6;

    /// <summary>
    /// A landing is roomy when the free air over it reaches at least this high above its ground, in yalms (the flight map keeps its
    /// margin, 1.5, below whatever hangs overhead, so that is 4.5 clear). Less, and something hangs over the ground there: an
    /// aetheryte's crystal over the base round it (Heritage Found's Electrope Strike: 3.7 clear) is a collider no mount is set down
    /// under; the game kept the mount up there after Dismount, and it couldn't climb straight out either. The map can't tell such a
    /// collider from a branch or an eave (it keeps no materials), so roomy landings are preferred and tight ones are still taken
    /// where no roomy one works (<see cref="Finish"/>); a landing the game then refuses is tried once elsewhere (<see cref="Trip"/>).
    /// A starting value.
    /// </summary>
    internal const float LandingRoom = 3f;

    /// <summary>
    /// Near a landing refused this trip or earlier in this session. Only this decides that straight down is no landing or that a flight
    /// may end over the ground: the saved refusals (<see cref="TripVariation.RefusedKnown"/>) are a soft preference
    /// and never fail a trip on their own.
    /// </summary>
    internal static bool RefusedBefore(Vector3 landing, TripVariation variation)
        => variation.RefusedLanding is { } refused && Vector3.Distance(landing, refused) < LandingChoice.AwayFromRefused
            || variation.RefusedBefore is { } earlier && Vector3.Distance(landing, earlier) < LandingChoice.AwayFromRefused;

    /// <summary>
    /// A landing near one the game refused this trip or an earlier trip to the same place (<see cref="TripVariation.RefusedLanding"/>,
    /// <see cref="TripVariation.RefusedBefore"/>): never taken.
    /// </summary>
    internal static bool Refused(Vector3 landing, TripVariation variation)
        => RefusedBefore(landing, variation)
            || variation.RefusedKnown is { } known && known.Any(k => Vector3.Distance(landing, k) < LandingChoice.AwayFromRefused);

    /// <summary>
    /// Which landings one search of <see cref="Finish"/> takes: never one near a refused landing; roomy ones only (<see cref="LandingRoom"/>;
    /// a map that can't tell counts as roomy), unless <paramref name="tight"/>; and, for the trip <paramref name="leave"/>, none better
    /// left (<see cref="LandingChoice.BetterLeft"/>, or floor marked "no landing", with <paramref name="clearBeside"/> also all round it as far as the mount may
    /// come down off its spot) nor any much further from the goal than those. Notes what it left out.
    /// </summary>
    private sealed class LandingRule(bool tight, TripRequest? leave = null, bool clearBeside = false)
    {
        private float leftOff = float.PositiveInfinity;

        public bool TooTightSeen { get; private set; }

        /// <summary>A spot that would do was left out as better left.</summary>
        public bool LeftSeen => float.IsFinite(leftOff);

        /// <summary>A spot on good floor was left out for the marked floor beside it.</summary>
        public bool MarkedBesideSeen { get; private set; }

        /// <summary>Whether the mount may be brought down on <paramref name="landing"/> from the free air <paramref name="free"/> over it.</summary>
        public bool Allows(ITripMaps maps, Vector3 free, Vector3 landing, TripVariation variation)
        {
            if (Refused(landing, variation)) return false;
            // Down through the top of a lake: the mount comes to rest on the water, not on the bed.
            if (maps.DiveSurface(free) is { } surface && landing.Y < surface.Y - 0.5f) return false;
            if (!tight && maps.FreeHeight(free, free) is { } room && free.Y + room - landing.Y < LandingRoom)
            {
                TooTightSeen = true;
                return false;
            }
            if (leave is not { } r) return true;
            var off = Flat(landing, r.To);
            if (!LandingChoice.BetterLeft(landing, r.Occupied, variation) && !maps.NoLanding(landing))
            {
                var beside = clearBeside && LandingChoice.Round(landing, Trip.LandOver).Any(maps.NoLanding);
                if (!beside) return off <= leftOff + LandingChoice.Further;
                MarkedBesideSeen = true;
            }
            leftOff = MathF.Min(leftOff, off);
            return false;
        }
    }

    /// <summary>
    /// A landing on the goal's own ground: out along a walk from the goal (towards the character's ground), the first
    /// point with free air over it that the flight reaches and that comes down on that same ground, checked by a walk
    /// from it to the goal. The flight found is led to it (<see cref="FlightTo"/>). At most <see cref="LandingChecks"/> walks in all.
    /// A missing tile can be tried again.
    /// </summary>
    /// <param name="reached">The flight found to the free air nearest the goal (its first point is where the flight starts).</param>
    private static async Task<NavAnswer<TripPlan?>> OnTheGoalsGround(ITripMaps maps, TripRequest r, AirPath reached, AirMode mode, Vector3 ground, CancellationToken cancel,
        Turns turns, TripVariation variation, LandingRule rule, Departure takeOff, bool keepSide)
    {
        var start = reached.Points[0].Position;
        // First only as far out as the ground near the goal: the whole walk towards a character far off waits for every part of the map between.
        if (NearTheGoal() is { } near && await maps.WalkOnFloor(r.To, near, cancel).ConfigureAwait(false) is { IsReady: true, Value: { End: PathEnd.Complete, Corners.Count: > 1 } local }
            && local.CanWalkLinks() && await LandingOn(AlongWalk(local.Corners)).ConfigureAwait(false) is { Value: { } here }) return new(NavStatus.Ready, here);
        // No landing near it: further out along the way to the character, as far as the map goes.
        var fromGoal = await maps.WalkOnFloor(r.To, ground, cancel).ConfigureAwait(false);
        if (!fromGoal.IsReady || fromGoal.Value is not { } outward) return new(fromGoal.Status, null);
        // An airborne rider can be outside the walking map. The goal can still have a landing nearby.
        IReadOnlyList<Vector3> approach = outward.Corners.Count > 0 && outward.CanWalkLinks() ? outward.Corners : [r.To];
        var found = await LandingOn(Spots(approach)).ConfigureAwait(false);
        return found.Value == null && found.IsReady && outward.End == PathEnd.NeedsTiles ? new(NavStatus.NotReady, null) : found;

        // Ground joined to the goal's own, some way towards the character; null where it is close itself, or the map there isn't built or has none.
        Vector3? NearTheGoal()
        {
            var towards = (ground - r.To) with { Y = 0 };
            return towards.Length() < LandingWindow + LandingWindowSlack ? null
                : maps.JoinedGroundNear(r.To + Vector3.Normalize(towards) * LandingWindow, LandingWindowSlack, LandingWindowSlack, r.To);
        }

        async Task<NavAnswer<TripPlan?>> LandingOn(IEnumerable<(Vector3 At, float Level)> spots)
        {
            var status = NavStatus.Ready;
            var checks = 0;
            var tried = new List<Vector3>();
            foreach (var (at, level) in spots)
            {
                if (maps.AirNear(at + new Vector3(0, 1, 0), mode, start) is not { } free) continue;
                if (Flat(free, at) > LandingAcross) continue;
                var below = maps.GroundUnder(free, LandDepth);
                if (!below.IsReady) { status = below.Status; continue; }
                if (below.Value is not { } floor || MathF.Abs(floor - at.Y) > level) continue;
                var landing = new Vector3(free.X, floor, free.Z);
                if (tried.Exists(t => SameLanding(t, landing)) || !rule.Allows(maps, free, landing, variation)) continue;
                tried.Add(landing);
                if (++checks > LandingChecks) break;
                var walk = await maps.WalkOnFloor(landing, r.To, cancel).ConfigureAwait(false);
                if (!walk.IsReady) { status = walk.Status; continue; }
                if (walk.Value is not { } path) continue;
                if (path.End == PathEnd.NeedsTiles) status = NavStatus.NotReady;
                if (!JoinedAtGoal(path, r, maps) || Vector3.Distance(path.Corners[0], landing) > GroundLink.Reach) continue;
                var air = Straighter(maps, r, FlightTo(maps, reached, free, mode, keepSide, cancel), takeOff);
                if (!air.Complete || air.Points[^1].Medium != AirMedium.Air) continue;
                return new(NavStatus.Ready, AfterLanding(maps, r, Along(air, mode, landing, turns, takeOff), landing, path, turns));
            }
            return new(status, null);
        }
    }

    /// <summary>A landing is looked for first on the goal's ground up to about this far from it, towards the character, and how far off that line the ground may lie.</summary>
    private const float LandingWindow = 30f, LandingWindowSlack = 10f;

    /// <summary>
    /// The flight to a nearby landing: adjust the final approach or add a short hop through free air,
    /// where the map shows the hop clear (<see cref="ITripMaps.AirTurnClear"/>, no search: the spots lie a few yalms from it); else, for a
    /// second flight (<paramref name="keepSide"/>), the flight found up to its last corner before its end and a flight searched on from
    /// there, so it keeps the side it went round (a search from the start goes the first flight's way: found on real zones); else a flight
    /// searched to it from the start, as released for first flights.
    /// </summary>
    internal static AirPath FlightTo(ITripMaps maps, AirPath reached, Vector3 free, AirMode mode, bool keepSide = false, CancellationToken cancel = default)
    {
        if (reached is { Complete: true, Points.Count: > 1 } && reached.Points[^1] is { Medium: AirMedium.Air } end)
        {
            if (Vector3.DistanceSquared(end.Position, free) < 1e-4f) return reached;
            // A short hop beside or behind the end can make a right angle or even turn the mount back.
            // Prefer a checked final approach from the last air corner, retaining all earlier turns.
            var hop = free - end.Position;
            var prior = reached.Points[^2];
            var shortHop = hop.Length() <= StraightHop && MathF.Abs(hop.Y) <= WaypointTurns.MaxVerticalFraction * hop.Length()
                && maps.AirTurnClear(end.Position, free);
            if (prior.Medium == AirMedium.Air && (shortHop || Flat(end.Position, free) <= 2f))
            {
                var incoming = new Vector2(end.Position.X - prior.Position.X, end.Position.Z - prior.Position.Z);
                var outgoing = new Vector2(hop.X, hop.Z);
                var alignment = Vector2.Dot(incoming, outgoing);
                if (shortHop || alignment < -0.5f * incoming.Length() * outgoing.Length())
                {
                    var prefix = reached.Points.Take(reached.Points.Count - 1);
                    var kept = reached.Length - Vector3.Distance(prior.Position, end.Position);
                    var direct = free - prior.Position;
                    if (MathF.Abs(direct.Y) <= WaypointTurns.MaxVerticalFraction * direct.Length() && maps.AirTurnClear(prior.Position, free))
                        return new AirPath(AirEnd.Complete, AirReason.None, [.. prefix, new(free, AirMedium.Air)],
                            kept + direct.Length(), reached.Settled);
                    // If the low diagonal brushes ground, try coming down from above instead of turning back.
                    for (var rise = 1; rise <= 3 && alignment <= 0; rise++)
                    {
                        var over = free + Vector3.UnitY * rise;
                        var diagonal = over - prior.Position;
                        if (MathF.Abs(diagonal.Y) > WaypointTurns.MaxVerticalFraction * diagonal.Length()
                            || !maps.AirTurnClear(prior.Position, over) || !maps.AirTurnClear(over, free)) continue;
                        return new AirPath(AirEnd.Complete, AirReason.None, [.. prefix, new(over, AirMedium.Air), new(free, AirMedium.Air)],
                            kept + diagonal.Length() + rise, reached.Settled);
                    }
                }
            }
            if (shortHop)
                return new AirPath(AirEnd.Complete, AirReason.None, [.. reached.Points, new AirPoint(free, AirMedium.Air)],
                    reached.Length + Vector3.Distance(end.Position, free), reached.Settled);
            if (keepSide && reached.Points.Count > 2 && reached.Points[^2] is { Medium: AirMedium.Air } corner
                && maps.Fly(corner.Position, free, mode, cancel) is { Complete: true, Points.Count: > 1 } onward && onward.Points.All(p => p.Medium == AirMedium.Air))
            {
                var kept = reached.Length - Vector3.Distance(corner.Position, end.Position);
                return new AirPath(AirEnd.Complete, AirReason.None, [.. reached.Points.Take(reached.Points.Count - 1), .. onward.Points.Skip(1)],
                    kept + onward.Length, reached.Settled + onward.Settled);
            }
        }
        return maps.Fly(reached.Points[0].Position, free, mode, cancel);
    }

    /// <summary>A landing beside the flight's end is reached by a straight hop on from the flight found at most this far (else a flight is searched to it).</summary>
    internal const float StraightHop = 12f;

    /// <summary>Two landings this near each other (across, and on the same level) are one.</summary>
    private static bool SameLanding(Vector3 a, Vector3 b) => Flat(a, b) < LandingChoice.Same && MathF.Abs(a.Y - b.Y) < SameLevel;

    /// <summary>A ring round the goal's floor is looked at this far out (where the walk out from it is short).</summary>
    private static readonly float[] LandingRings = { 3f, 6f };
    private const int RingDirections = 8;

    /// <summary>
    /// Where a landing on the goal's ground is looked for, each with how far off the ground's height there may be: along
    /// the walk out from the goal (<see cref="NearLandings"/>, then every <see cref="MouthStep"/> to
    /// <see cref="MouthReach"/>), then rings round its start (the goal's floor), whose own height isn't known.
    /// </summary>
    /// <returns>Each spot, and how far its ground's height may be off.</returns>
    private static IEnumerable<(Vector3 At, float Level)> Spots(IReadOnlyList<Vector3> walk)
    {
        foreach (var spot in AlongWalk(walk)) yield return spot;
        foreach (var radius in LandingRings)
            for (var i = 0; i < RingDirections; i++)
            {
                var angle = i * MathF.Tau / RingDirections;
                yield return (walk[0] + new Vector3(MathF.Cos(angle) * radius, 0, MathF.Sin(angle) * radius), RingLevel);
            }
    }

    private static IEnumerable<(Vector3 At, float Level)> AlongWalk(IReadOnlyList<Vector3> walk)
    {
        var d = 0f;
        var next = 0;
        while (d <= MouthReach && At(walk, d) is { } p)
        {
            yield return (p, SameLevel);
            d = ++next < NearLandings.Length ? NearLandings[next] : d + MouthStep;
        }
    }

    /// <summary>A ring's point lies at the floor's height, not the ground's there: its ground may be this much higher or lower.</summary>
    private const float RingLevel = 2f;

    /// <summary>The point <paramref name="d"/> yalms along a walk, or null past its end.</summary>
    private static Vector3? At(IReadOnlyList<Vector3> walk, float d)
    {
        if (d <= 0) return walk[0];
        var gone = 0f;
        for (var i = 1; i < walk.Count; i++)
        {
            var leg = walk[i] - walk[i - 1];
            var length = leg.Length();
            if (gone + length >= d) return walk[i - 1] + leg * ((d - gone) / MathF.Max(length, 1e-4f));
            gone += length;
        }
        return null;
    }

    /// <summary>
    /// Whether a trip is flown where a flight exists, however the walk there turns out: the straight line alone, less what a walk may end short
    /// of the goal, is as long as <see cref="FlyFrom"/>. Not one that keeps its way on the ground or over links.
    /// </summary>
    private static bool FlownAnyway(TripRequest r, TripVariation variation)
        => r.MayFly && (r.Mounted || r.MayMount) && !r.LandOnGoal && variation.Keep is null or RouteKind.Flight or RouteKind.SecondFlight
            && Vector3.Distance(r.From, r.To) >= FlyFrom + MathF.Max(MathF.Max(r.Range, r.EndRange), Beside) + GoalSnapAcross;

    private static float WalkAfterFlight(TripPlan plan) => plan.Legs.Where(l => l.Kind == LegKind.Walk).Sum(l => l.Length);

    /// <summary>
    /// At most this many stretches of air on the way out are tried (a cave can open into another closed one), each with at most this
    /// many flight searches.
    /// </summary>
    private const int RideOutTries = 3;

    /// <summary>What the stop at the way out costs, where the flight is worked out again: a ride-out has to win by more.</summary>
    private const float RideOutStop = 2f;

    /// <summary>
    /// The air where the character stands is shut in (a cave, a hall, a town under a dome) and doesn't join the goal's, or the flight map
    /// has none there at all (it leaves out caves without an aetheryte): along the walk to the goal, the first ground under other air,
    /// ridden to, and the flight from there. A flight that leaves a long walk (it only crosses a second cave) is taken when none further
    /// on is quicker. Null when the walk never comes out, takes a crossing before it does, or no flight goes on from there. The trip
    /// works its flight out again once it is there (<see cref="Trip"/>).
    /// </summary>
    private static async Task<TripPlan?> RideOut(ITripMaps maps, TripRequest r, GroundPath walk, CancellationToken cancel, Turns turns, TripVariation variation,
        TripTimeModel model, ExitGuard? exits)
    {
        TripPlan? shorter = null;
        var airs = new List<(Vector3 At, int Tries)>();
        if (AirOver(r.From) is { } inside) airs.Add((inside, RideOutTries));
        var most = airs.Count + RideOutTries;
        var corners = walk.Corners;
        var gone = 0f;
        for (var i = 1; i < corners.Count; i++)
        {
            if (walk.Links.Any(l => l.Corner < i)) return shorter;
            var leg = corners[i] - corners[i - 1];
            var length = leg.Length();
            if (length < 1e-4f) continue;
            for (var d = MouthStep - gone % MouthStep; d <= length; d += MouthStep)
            {
                var at = corners[i - 1] + leg / length * d;
                if (Vector3.Distance(at, r.To) < FlyFrom) return shorter;
                if (AirOver(at) is not { } free) continue;
                var air = airs.FindIndex(a => maps.AirNear(free, AirMode.Fly, a.At) is { } same && Vector3.Distance(same, free) < 0.1f);
                if (air < 0)
                {
                    if (airs.Count >= most) return shorter;
                    air = airs.Count;
                    airs.Add((free, 0));
                }
                if (airs[air].Tries >= RideOutTries) continue;
                airs[air] = airs[air] with { Tries = airs[air].Tries + 1 };
                var (flown, _, _) = await Flown(maps, r with { From = at, Mounted = true }, at, cancel, turns, variation, model, exits).ConfigureAwait(false);
                if (flown is { Failure: null, LastResort: false })
                {
                    var way = corners.Take(i).Append(at).ToArray();
                    var plan = flown with { MountFirst = !r.Mounted, Legs = [new TripLeg(LegKind.Walk, way) { Turn = turns.Riding }, .. flown.Legs] };
                    if (WalkAfterFlight(flown) < FlyFrom)
                        return shorter != null && model.Estimate(shorter, r).Seconds <= model.Estimate(plan, r).Seconds ? shorter : plan;
                    shorter ??= plan;
                    airs[air] = airs[air] with { Tries = RideOutTries };
                }
            }
            gone += length;
        }
        return shorter;

        // The nearest free air can lie behind a wall or over the roof: only what is right over this ground counts.
        Vector3? AirOver(Vector3 at)
            => maps.Lift(at + Vector3.UnitY, AirMode.Fly) is { } free && Flat(free, at) <= LandingAcross
                && maps.GroundUnder(free, LandDepth).Value is { } floor && MathF.Abs(floor - at.Y) <= SameLevel ? free : null;
    }

    /// <summary>Out along a walking path from the goal: the first point with open air over it that the flight reaches.</summary>
    private static Vector3? Mouth(ITripMaps maps, IReadOnlyList<Vector3> fromGoal, AirMode mode, Vector3 start)
    {
        var gone = 0f;
        for (var i = 1; i < fromGoal.Count && gone < MouthReach; i++)
        {
            var leg = fromGoal[i] - fromGoal[i - 1];
            var length = leg.Length();
            if (length < 1e-4f) continue;
            for (var d = MouthStep - gone % MouthStep; d <= length && gone + d < MouthReach; d += MouthStep)
            {
                var at = fromGoal[i - 1] + leg / length * d;
                if (maps.AirNear(at + new Vector3(0, 1, 0), mode, start) is { } free && Vector2.Distance(new(free.X, free.Z), new(at.X, at.Z)) <= 4f)
                    return free;
            }
            gone += length;
        }
        return null;
    }

    /// <summary>Whether a ground path gets there, and if not, the plain reason and whether it passes.</summary>
    private static string ClosedGate => L("the way is closed by a gate a quest opens");

    private static bool EndsAtGate(GroundPath ground, ITripMaps? maps, Vector3 goal)
        => ground.End is PathEnd.Unreachable or PathEnd.Complete && ground.Corners.Count > 0
            && ground.Corners[^1] != goal && maps?.QuestGateAhead(ground.Corners[^1], goal) == true;

    private static (bool OnFoot, string Why, bool Passing) Judge(GroundPath ground, Vector3 goal, float range, ITripMaps? maps = null,
        float rise = BesideRise, Vector3? holder = null, bool onLift = false)
    {
        if (EndsAtGate(ground, maps, goal)) return (false, ClosedGate, false);
        if (!ground.CanTraverseLinks()) return (false, L("the route needs a crossing the character cannot take"), false);
        switch (ground.End)
        {
            case PathEnd.StartOffMesh: return (false, L("the map has no ground where you stand (step a few yalms and try again)"), false);
            case PathEnd.GoalOffMesh: return (false, L("the map has no ground near it"), false);
            case PathEnd.NeedsTiles: return (false, L("the map round there is still being built (try again in a moment)"), true);
        }
        if (ground.Corners.Count == 0) return (false, L("the map found no way on foot"), false);
        var end = ground.Corners[^1];
        if (ground.End == PathEnd.Complete || Near(end, goal, range, rise))
        {
            if (!onLift && maps != null && UpOnALedge(maps, ground, goal, holder) is { } ledge) return (false, ledge, false);
            return (true, "", false);
        }
        var flat = Vector2.Distance(new Vector2(end.X, end.Z), new Vector2(goal.X, goal.Z));
        // Within reach across: the way is out by height (it stays on other ground over or under the goal).
        if (flat <= MathF.Max(range, Beside))
        {
            var off = MathF.Abs(end.Y - goal.Y);
            return (false, end.Y > goal.Y ? L($"on foot the map's way ends {off:0} yalms above it") : L($"on foot the map's way ends {off:0} yalms below it"), false);
        }
        return (false, L($"on foot the map's way ends {flat:0} yalms short of it"), false);
    }

    /// <summary>
    /// Whether a ground path reaches <paramref name="goal"/> without map context. Use <see cref="MapWalks"/>
    /// for the additional checks on ledges, platforms and gates.
    /// </summary>
    public static bool WalkGetsThere(GroundPath ground, Vector3 goal, float range) => Judge(ground, goal, range).OnFoot;

    /// <summary>A way on the ground ending at <paramref name="a"/> gets to the goal (within its range, or right beside it, across; little above or below).</summary>
    internal static bool GetsThere(Vector3 a, Vector3 goal, float range, float rise = BesideRise) => Near(a, goal, range, rise);

    /// <summary>Within the range across (at least <see cref="Beside"/>) and <paramref name="rise"/> up or down (<see cref="TripRequest.Rise"/>).</summary>
    private static bool Near(Vector3 a, Vector3 goal, float range, float rise)
        => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(goal.X, goal.Z)) <= MathF.Max(range, Beside) && MathF.Abs(a.Y - goal.Y) <= MathF.Max(rise, BesideRise);

    private static string NoFlight(NavStatus flight) => flight switch
    {
        NavStatus.NoFlightHere => L("nobody flies here"),
        NavStatus.NoFlightMap => L("this zone's flight map couldn't be made"),
        NavStatus.NotReady => L("the flight map is still being built"),
        _ => L("there's no flight map"),
    };

    /// <param name="goalSide">
    /// The failure lies on the goal's side (<see cref="GoalSide"/>): only then is it the map's answer (<see cref="TripPlan.MapAnswer"/>).
    /// One about where the character stands (off the map, on a roof with no way down, unable to fly or land here) is fixed by a step aside.
    /// </param>
    private static TripPlan MapFailure(string why, bool needsTiles, bool goalSide)
        => TripPlan.Fail(why, retryable: needsTiles) with { NeedsTiles = needsTiles, MapAnswer = !needsTiles && goalSide };

    /// <summary>
    /// A ground path that fails on the goal's side: no ground near the goal, or a way with crossings the character can take that ends
    /// short of it, at a closed gate or on a ledge above it. Not one that starts off the map, waits for tiles or found no way at all,
    /// nor one that starts on a small island of its own (a crate, a prop, yard furniture, a doorway sliver, a ledge): the way never
    /// leaves it, and a step aside changes the answer.
    /// </summary>
    /// <param name="startMaps">
    /// The maps, for a path from where the character stands (or right below it); null for one from a landing the planner chose,
    /// which a step aside doesn't move. With maps present, an unanswered island check is not evidence that the start is on
    /// the main ground.
    /// </param>
    /// <param name="walk">The original trip, only for a walk from the character.</param>
    private static bool GoalSide(GroundPath ground, ITripMaps? startMaps, TripRequest? walk = null)
    {
        if (ground.End == PathEnd.GoalOffMesh) return true;
        var path = ground.Corners;
        if (ground.End is PathEnd.StartOffMesh or PathEnd.NeedsTiles || path.Count == 0 || !ground.CanTraverseLinks()) return false;
        if (startMaps == null) return true;
        // Moonshade Isle has only 244 polygons. At the shore even a one-yalm walk ends hundreds
        // of yalms short. Use the span of the connected ground, independent of where the walk began.
        var farShort = walk is { MayFly: false } && ground.End == PathEnd.Unreachable
            && Flat(path[^1], walk.To) > MathF.Max(50f, 2 * walk.Range);
        return startMaps.SmallIsland(path[0], farShort ? 50f : float.PositiveInfinity) == false;
    }

    private static TripPlan NotAnswered(NavStatus status, string what) => status switch
    {
        NavStatus.Off or NavStatus.NotMapped or NavStatus.WardUnavailable => TripPlan.Fail(MapReadiness.Reason(status)!),
        _ => TripPlan.Fail(L($"The map of {what} is still being built; try again in a moment."), retryable: true)
            with { NeedsTiles = status == NavStatus.NotReady },
    };
}
