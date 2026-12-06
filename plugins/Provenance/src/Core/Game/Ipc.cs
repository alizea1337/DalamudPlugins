using System;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game;

/// <summary>Small helpers so a missing or unloaded plugin never throws into the run.</summary>
internal static class Ipc
{
    public static bool IsLoaded(string internalName)
        => Services.PluginInterface.InstalledPlugins.Any(p => p.InternalName == internalName && p.IsLoaded);

    public static T? Func<T>(string name, T? fallback = default)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<T>(name).InvokeFunc(); }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            return fallback;
        }
    }

    /// <summary>
    /// Like <see cref="Func{T}"/>, but says whether the plugin answered: one that's loaded may not offer the call
    /// (yet, or any more), and a fallback can't be told from its answer.
    /// </summary>
    public static bool TryFunc<T>(string name, out T? value)
    {
        try
        {
            value = Services.PluginInterface.GetIpcSubscriber<T>(name).InvokeFunc();
            return true;
        }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            value = default;
            return false;
        }
    }

    public static TR? Func<T1, TR>(string name, T1 arg, TR? fallback = default)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<T1, TR>(name).InvokeFunc(arg); }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            return fallback;
        }
    }

    public static TR? Func<T1, T2, T3, TR>(string name, T1 a, T2 b, T3 c, TR? fallback = default)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<T1, T2, T3, TR>(name).InvokeFunc(a, b, c); }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            return fallback;
        }
    }

    public static TR? Func<T1, T2, TR>(string name, T1 a, T2 b, TR? fallback = default)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<T1, T2, TR>(name).InvokeFunc(a, b); }
        catch (Exception e)
        {
            Services.Log.Verbose("IPC {Name} failed: {Message}", name, e.Message);
            return fallback;
        }
    }

    public static bool Action(string name)
    {
        try { Services.PluginInterface.GetIpcSubscriber<object>(name).InvokeAction(); return true; }
        catch (Exception e)
        {
            Services.Log.Warning("IPC {Name} failed: {Message}", name, e.Message);
            return false;
        }
    }

    public static bool Action<T1>(string name, T1 arg)
    {
        try { Services.PluginInterface.GetIpcSubscriber<T1, object>(name).InvokeAction(arg); return true; }
        catch (Exception e)
        {
            Services.Log.Warning("IPC {Name} failed: {Message}", name, e.Message);
            return false;
        }
    }
}

/// <summary>
/// What finds paths and moves the character on Provenance's trips: vnavmesh through its IPC, or Provenance's own
/// navigation (behind "Use Provenance's own navigation"). The activities only ever see <see cref="Vnav"/>.
/// </summary>
internal interface INavigator
{
    /// <summary>For messages: "vnavmesh", "Provenance's navigation".</summary>
    string Name { get; }
    /// <summary>For messages: "vnavmesh's", "Provenance's".</summary>
    string Owner { get; }
    /// <summary>For messages: "vnavmesh's map", "Provenance's map".</summary>
    string MapName { get; }
    bool Available { get; }
    bool Ready { get; }
    string? ReadinessProblem => null;
    float BuildProgress { get; }
    bool Busy { get; }
    /// <summary>The movement request currently running, when this navigator can identify it.</summary>
    ulong? ActiveRequest => null;
    /// <summary>The request has interacted with a transport holder and is still taking that link.</summary>
    LinkEventState LinkEventFor(ulong request) => LinkEventState.None;
    bool Pathfinding { get; }
    string? RouteMapStatus => null;
    Vector3? ResolvedFloor => null;
    Vector3? CoveredFloor(Vector3 guess) => null;
    /// <summary>The trip is bringing the character down (a flight that lands lies ahead or is under way); vnavmesh: never said.</summary>
    bool Landing { get; }
    /// <summary>
    /// The trip is walking to the varied spot it ends at, inside its caller's range (<see cref="Logic.Nav.Move.Trip.ToEndSpot"/>):
    /// the caller lets it get there before judging whether it has arrived; vnavmesh: never.
    /// </summary>
    bool ToEndSpot => false;
    /// <param name="mayMount">It may mount up on its own (Provenance's navigation only; vnavmesh never mounts).</param>
    bool MoveTo(Vector3 destination, bool fly, bool mayMount = true, RouteFloor floor = RouteFloor.Exact);
    /// <param name="variedWithin">
    /// The caller's own range (its reach to talk or gather, wider than <paramref name="range"/>), when the trip may end anywhere inside
    /// it (an NPC, a vendor, an ordinary node): Provenance's own navigation then ends at a varied spot on the side it arrives from,
    /// inside it; 0: the end is as asked. vnavmesh ignores it.
    /// </param>
    /// <param name="exactLanding">
    /// A flight comes down on the first landing that works (a landing the player saved): Provenance's own navigation otherwise varies
    /// it a little (<see cref="TripRequest.ExactLanding"/>); vnavmesh ignores it.
    /// </param>
    /// <param name="rideFollows">The caller mounts up straight after this walk: Sprint isn't pressed on it (<see cref="TripRequest.RideFollows"/>); vnavmesh ignores it.</param>
    /// <param name="rise">
    /// How far above or below the destination the trip counts as there (<see cref="TripRequest.Rise"/>); 0: the usual. vnavmesh ignores it.
    /// </param>
    bool MoveCloseTo(Vector3 destination, bool fly, float range, bool mayMount = true, bool preciseEnd = false,
        double? mapWaitSeconds = null, RouteFloor floor = RouteFloor.Exact, float variedWithin = 0, bool exactLanding = false, bool rideFollows = false,
        float rise = 0);
    Vector3? FlagPoint { get; }
    Vector3? NearestPoint(Vector3 near, float halfXz, float halfY);
    void Stop();
    System.Threading.Tasks.Task<System.Collections.Generic.List<Vector3>>? GroundPath(Vector3 from, Vector3 to);
    /// <summary>Why the last trip ended without arriving; kept until the next trip starts. Null with vnavmesh.</summary>
    Logic.Nav.Move.NavFailure? Failure { get; }
    /// <summary>The last trip ended as close as the map gets to its goal (the goal itself out of reach); kept until the next trip starts. Null with vnavmesh.</summary>
    Logic.Nav.Move.NavShort? Short { get; }
    /// <summary>
    /// For the teleport choice: the planned seconds from each of <paramref name="froms"/> to <paramref name="goal"/> in <paramref name="zone"/>,
    /// on the zone's live map or its saved one (<see cref="Logic.Nav.Move.ZoneTravelTimes"/>), worked out on the thread pool; null for all
    /// when there is no map to plan on. Null (no task) with vnavmesh, whose maps can't be asked so.
    /// </summary>
    System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<float?>?>? TravelTimes(uint zone, Vector3 goal, float range,
        System.Collections.Generic.IReadOnlyList<Vector3> froms, bool mayFly, System.Threading.CancellationToken cancel, bool mayMount = true,
        Logic.Nav.Move.TripTimeModel? times = null) => null;
    /// <summary>The time model for trips in a zone (the values measured on this PC and the zone's speeds); vnavmesh: the starting values.</summary>
    Logic.Nav.Move.TripTimeModel TimesIn(uint zone) => Logic.Nav.Move.TripTimeModel.Starting;
    /// <summary>The time model a trip asked now in a zone is planned with (Sprint, Jog); vnavmesh: <see cref="TimesIn"/>.</summary>
    Logic.Nav.Move.TripTimeModel TripTimesIn(uint zone) => TimesIn(zone);
}

/// <summary>vnavmesh: pathfinding and movement through its IPC.</summary>
internal sealed class Vnavmesh : INavigator
{
    public const string InternalName = "vnavmesh";

    public string Name => "vnavmesh";
    public string Owner => "vnavmesh's";
    public string MapName => L("vnavmesh's map");
    public bool Available => Ipc.IsLoaded(InternalName);
    public bool Ready => Ipc.Func("vnavmesh.Nav.IsReady", false);
    public float BuildProgress => Ipc.Func("vnavmesh.Nav.BuildProgress", -1f);
    public bool Busy => Ipc.Func("vnavmesh.SimpleMove.PathfindInProgress", false) || Ipc.Func("vnavmesh.Path.IsRunning", false);
    public bool Pathfinding => Ipc.Func("vnavmesh.SimpleMove.PathfindInProgress", false);
    public bool Landing => false;

    public bool MoveTo(Vector3 destination, bool fly, bool mayMount = true, RouteFloor floor = RouteFloor.Exact)
        => Ipc.Func("vnavmesh.SimpleMove.PathfindAndMoveTo", destination, fly, false);

    public Vector3? FlagPoint => Ipc.Func<Vector3?>("vnavmesh.Query.Mesh.FlagToPoint");

    public bool MoveCloseTo(Vector3 destination, bool fly, float range, bool mayMount = true, bool preciseEnd = false,
        double? mapWaitSeconds = null, RouteFloor floor = RouteFloor.Exact, float variedWithin = 0, bool exactLanding = false, bool rideFollows = false,
        float rise = 0)
        => Ipc.Func<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo", destination, fly, range, false);

    public Vector3? NearestPoint(Vector3 near, float halfXz, float halfY)
        => Ipc.Func<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint", near, halfXz, halfY);

    public void Stop() => Ipc.Action("vnavmesh.Path.Stop");

    public System.Threading.Tasks.Task<System.Collections.Generic.List<Vector3>>? GroundPath(Vector3 from, Vector3 to)
        => Ipc.Func<Vector3, Vector3, bool, System.Threading.Tasks.Task<System.Collections.Generic.List<Vector3>>>("vnavmesh.Nav.Pathfind", from, to, false);

    public Logic.Nav.Move.NavFailure? Failure => null;
    public Logic.Nav.Move.NavShort? Short => null;
}

/// <summary>
/// The navigator every trip uses: vnavmesh, or Provenance's own while "Use Provenance's own navigation" is on (with no
/// quiet fallback to vnavmesh: a trip it can't do fails with its reason, <see cref="Failure"/>). Switched off, it is
/// vnavmesh exactly as before. Reading it never changes anything; the switch itself stops the navigator it leaves
/// (<see cref="Switched"/>). Kept until vnavmesh is cut.
/// </summary>
internal static class Vnav
{
    public const string InternalName = Vnavmesh.InternalName;

    private static readonly Vnavmesh Mesh = new();
    private static INavigator? own;
    private static Func<bool> useOwn = () => false;

    /// <summary>Plugin.cs: Provenance's own navigator, used while <paramref name="on"/> says so.</summary>
    public static void Own(INavigator navigator, Func<bool> on)
    {
        own = navigator;
        useOwn = on;
    }

    /// <summary>Plugin.cs, on unload.</summary>
    public static void Forget()
    {
        own = null;
        useOwn = () => false;
    }

    /// <summary>The switch changed: the navigator left behind stops (a trip it was moving ends there).</summary>
    public static void Switched(bool toOwn)
    {
        INavigator? left = toOwn ? Mesh : own;
        if (left == null) return;
        try { if (left.Busy) left.Stop(); }
        catch (Exception e) { Services.Log.Warning(e, "Stopping the navigator switched away from failed"); }
    }

    private static INavigator Current => own != null && useOwn() ? own : Mesh;

    /// <summary>True while Provenance's own navigation moves the character.</summary>
    public static bool IsOwn => own != null && useOwn();

    public static string Name => Current.Name;
    public static string Owner => Current.Owner;
    public static string MapName => Current.MapName;
    public static bool Available => Current.Available;
    public static bool Ready => Current.Ready;
    public static string? ReadinessProblem => Current.ReadinessProblem;
    public static float BuildProgress => Current.BuildProgress;

    /// <summary>True while a path is being computed or walked.</summary>
    public static bool Busy => Current.Busy;

    public static ulong? ActiveRequest => Current.ActiveRequest;

    public static LinkEventState LinkEventFor(ulong? request) => request is { } id ? Current.LinkEventFor(id) : LinkEventState.None;

    /// <summary>True while a path is still being worked out: the character stands still meanwhile (a long flight can take several seconds).</summary>
    public static bool Pathfinding => Current.Pathfinding;
    public static string? RouteMapStatus => Current.RouteMapStatus;
    public static bool WaitingForRouteMap => Current.RouteMapStatus != null;
    public static Vector3? ResolvedFloor => Current.ResolvedFloor;
    public static Vector3? CoveredFloor(Vector3 guess) => Current.CoveredFloor(guess);

    /// <summary>Provenance's own navigation is bringing the character down (<see cref="Logic.Nav.Move.Trip.Landing"/>); never with vnavmesh.</summary>
    public static bool Landing => Current.Landing;

    /// <summary>Provenance's own navigation is walking to the varied spot its trip ends at (<see cref="Logic.Nav.Move.Trip.ToEndSpot"/>); never with vnavmesh.</summary>
    public static bool ToEndSpot => Current.ToEndSpot;

    /// <summary>
    /// Still moving on a trip given a time to finish: with vnavmesh until then; with Provenance's own navigation for as
    /// long as its trip runs (it lands, and its own limits bound it), so a caller never presses dismount over it.
    /// </summary>
    public static bool Moving(DateTime until) => Busy && (IsOwn || DateTime.UtcNow < until);

    /// <param name="mayMount">Provenance's own navigation may mount up on its own (vnavmesh never does).</param>
    public static bool MoveTo(Vector3 destination, bool fly, bool mayMount = true, RouteFloor floor = RouteFloor.Exact)
    {
        AskToStand();
        return Current.MoveTo(destination, fly, mayMount, floor);
    }

    /// <summary>
    /// A trip from a seat: the character is asked to stand up first (the activities wait meanwhile). The trip isn't refused for
    /// it, so no caller takes a seat for a failed walk.
    /// </summary>
    private static void AskToStand() => Seat.StandFirst("a trip");

    public static Vector3? FlagPoint => Current.FlagPoint;

    /// <summary>Walks until within <paramref name="range"/> of the destination.</summary>
    public static bool MoveCloseTo(Vector3 destination, bool fly, float range, bool mayMount = true, bool preciseEnd = false,
        double? mapWaitSeconds = null, RouteFloor floor = RouteFloor.Exact, float variedWithin = 0, bool exactLanding = false, bool rideFollows = false,
        float rise = 0)
    {
        AskToStand();
        return Current.MoveCloseTo(destination, fly, range, mayMount, preciseEnd, mapWaitSeconds, floor, variedWithin, exactLanding, rideFollows, rise);
    }

    /// <summary>Closest point on the walkable mesh to a spot (height guessed from where the player stands).</summary>
    public static Vector3? NearestPoint(Vector3 near, float halfXz, float halfY) => Current.NearestPoint(near, halfXz, halfY);

    public static void Stop() => Current.Stop();

    /// <summary>The walking path (no flying) between two points, worked out in the background; null when it can't be asked.</summary>
    public static System.Threading.Tasks.Task<System.Collections.Generic.List<Vector3>>? GroundPath(Vector3 from, Vector3 to) => Current.GroundPath(from, to);

    /// <summary>
    /// Why the last trip ended without arriving (Provenance's own navigation only; vnavmesh gives none), kept until the
    /// next trip starts: whether it passes (try again), was the player's doing, or is a real "can't get there".
    /// </summary>
    public static Logic.Nav.Move.NavFailure? Failure => Current.Failure;

    /// <summary>
    /// The last trip ended as close as the map gets to its goal, which is out of reach (Provenance's own navigation only),
    /// kept until the next trip starts: asking again from there starts nothing new for a moment.
    /// </summary>
    public static Logic.Nav.Move.NavShort? Short => Current.Short;

    /// <summary>For the teleport choice: the map's planned seconds from each place to a goal in a zone (null with vnavmesh, <see cref="INavigator.TravelTimes"/>).</summary>
    public static System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<float?>?>? TravelTimes(uint zone, Vector3 goal, float range,
        System.Collections.Generic.IReadOnlyList<Vector3> froms, bool mayFly, System.Threading.CancellationToken cancel, bool mayMount = true,
        Logic.Nav.Move.TripTimeModel? times = null)
        => Current.TravelTimes(zone, goal, range, froms, mayFly, cancel, mayMount, times);

    /// <summary>The time model for trips in a zone (<see cref="INavigator.TimesIn"/>).</summary>
    public static Logic.Nav.Move.TripTimeModel TimesIn(uint zone) => Current.TimesIn(zone);

    /// <summary>The time model a trip asked now in a zone is planned with (<see cref="INavigator.TripTimesIn"/>).</summary>
    public static Logic.Nav.Move.TripTimeModel TripTimesIn(uint zone) => Current.TripTimesIn(zone);

    private static bool hinted;

    /// <summary>
    /// For the end of a navigation failure message the player sees: " You can switch back to vnavmesh under Settings ›
    /// Navigation." the first time this session while Provenance's own navigation is on; nothing after that, or with vnavmesh.
    /// </summary>
    public static string SwitchBackHint()
    {
        if (!IsOwn || hinted) return "";
        hinted = true;
        return L(" You can switch back to vnavmesh under Settings › Navigation.");
    }
}
