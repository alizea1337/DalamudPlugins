using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Config;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Provenance's own navigation as trips use it (<see cref="Vnav"/> while the switch is on): works the way out on the
/// thread pool (<see cref="TripPlanner"/>), then each frame senses the character, ticks the trip (<see cref="Trip"/>),
/// presses mount, jump and dismount when it asks, and hands its heading to the movement hooks (<see cref="MoveHooks"/>).
/// The idle timers are reset only on frames the trip moves the character. A trip stops (and the hooks are released) on
/// the player's own input, a zone change, loading, a cutscene, being knocked out, the switch going off, a stop or the
/// plugin unloading; while the character is busy talking to someone it waits. Framework thread only.
/// </summary>
internal sealed unsafe class OwnNavigator : INavigator, IDisposable
{
    private const uint MountRoulette = 9, Jump = 2, Dismount = 23;
    /// <summary>MoveTo arrives this near.</summary>
    private const float MoveToRange = 0.6f;
    /// <summary>
    /// A trip asked for again to (about) the same place, the same way, carries on: within its range (at least this, at
    /// most <see cref="SamePlaceMost"/>), as the trips re-aim; a walk to an enemy is asked again every second as it moves.
    /// </summary>
    private const float SamePlaceLeast = 0.75f, SamePlaceMost = 3f;
    private static readonly TimeSpan LegacyEvery = TimeSpan.FromSeconds(1);

    private readonly Configuration config;
    private readonly NavMaps maps;
    private readonly MoveHooks hooks = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Stopwatch sinceLegacy = new();
    private Trip? trip;
    private Task<TripPlan>? planning;
    private CancellationTokenSource? cancel;
    private Vector3 destination;
    private bool fly;
    private uint territory;
    private bool announce;
    private bool hooked;
    private TripPhase lastPhase;
    private bool disposed;
    private double occupiedSince = double.NaN;
    /// <summary>Notes already said in the chat, by zone (cleared on a zone change).</summary>
    private readonly HashSet<(uint, string)> said = new();
    /// <summary>A trip waits this long at most while the character talks to someone.</summary>
    private static readonly TimeSpan OccupiedLimit = TimeSpan.FromMinutes(1);

    public OwnNavigator(Configuration config, NavMaps maps)
    {
        this.config = config;
        this.maps = maps;
    }

    public string Name => "Provenance's navigation";
    public string MapName => "Provenance's map";

    /// <summary>Always there while switched on (the hooks are checked when a trip starts).</summary>
    public bool Available => !disposed;

    /// <summary>The zone's map answers paths (built round the character at least; a path waits for the rest).</summary>
    public bool Ready => maps.Progress.Phase is MapPhase.Building or MapPhase.Ready;

    public float BuildProgress => maps.Progress.Phase is MapPhase.Ready ? 1f : maps.Progress.Percent / 100f;

    public bool Busy => trip is { Over: false };

    public bool Pathfinding => trip is { Phase: TripPhase.Planning or TripPhase.Replanning };

    public string? Failure { get; private set; }

    /// <summary>The camera hook was found (the setting can work).</summary>
    public bool CanTurnCamera => hooks.CanTurnCamera;

    /// <summary>How the last trip ended, for the bug report.</summary>
    private string lastOutcome = "none yet";

    /// <summary>One line for the bug report: the movement hooks, the camera setting, the trip now or how the last one ended.</summary>
    public string Report(bool turnCamera)
        => $"Own movement: hooks {(hooks.Ready ? "found" : hooks.Failure != null ? "missing" : "not set up yet")}{(hooks.CanTurnCamera ? "" : ", no camera hook")}, "
           + $"camera turning {(turnCamera ? "on" : "off")}; trip: {(trip is { Over: false } t ? t.Phase.ToString() : "none")}; last: {lastOutcome}";

    public bool MoveTo(Vector3 destination, bool fly) => Go(destination, fly, MoveToRange, mayMount: fly, announce: false);

    public bool MoveCloseTo(Vector3 destination, bool fly, float range) => Go(destination, fly, MathF.Max(range, 0.5f), mayMount: fly, announce: false);

    /// <summary>Starts a trip (the one going on is replaced, unless it goes to the same place the same way). False when it can't start, with <see cref="Failure"/>.</summary>
    /// <param name="mayMount">It may mount up (where the zone allows): the trips through <see cref="Vnav"/> only when they may fly (a trip
    /// on foot may carry something a mount would drop), the test command always.</param>
    public bool Go(Vector3 to, bool mayFly, float range, bool mayMount, bool announce)
    {
        if (disposed) return false;
        if (trip is { Over: false } && Vector3.Distance(to, destination) <= Math.Clamp(range, SamePlaceLeast, SamePlaceMost) && mayFly == fly) return true;
        End(null, release: false);
        Failure = null;
        if (Services.Objects.LocalPlayer is not { } me)
        {
            Failure = "Log in first.";
            return false;
        }
        if (!hooks.Ensure())
        {
            Failure = hooks.Failure;
            return false;
        }
        var c = Services.Condition;
        var zone = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(Services.ClientState.TerritoryType);
        var mountsHere = zone?.Mount ?? false;
        var mounted = c[ConditionFlag.Mounted];
        var inAir = c[ConditionFlag.InFlight] || c[ConditionFlag.Diving];
        var request = new TripRequest(me.Position, to, range,
            MayFly: mayFly && (inAir || Travel.MayFlyHere()),
            MayMount: mayMount && mountsHere,
            Mounted: mounted, InAir: inAir, Diving: c[ConditionFlag.Diving]);
        destination = to;
        fly = mayFly;
        if (Services.ClientState.TerritoryType != territory) said.Clear();
        territory = Services.ClientState.TerritoryType;
        this.announce = announce;
        trip = new Trip(request, Environment.TickCount, OpenAhead);
        trip.Begin(Now);
        lastPhase = TripPhase.Planning;
        occupiedSince = double.NaN;
        hooks.ClearFault();
        StartPlanning(request);
        Note($"trip to {Where(to)} from {Where(me.Position)} ({Vector3.Distance(me.Position, to):0} yalms, within {range:0.#}{(mayFly ? ", may fly" : "")}{(mounted ? ", mounted" : "")}{(inAir ? ", in the air" : "")})");
        return true;
    }

    /// <summary>Stops the trip; a stop asked for is no failure.</summary>
    public void Stop()
    {
        if (trip is { Over: false }) Note("stopped");
        End(null, release: true);
        Failure = null;
    }

    public Vector3? FlagPoint
    {
        get
        {
            var agent = AgentMap.Instance();
            if (agent == null || agent->FlagMarkerCount == 0) return null;
            var flag = agent->FlagMapMarkers[0];
            if (flag.TerritoryId != Services.ClientState.TerritoryType) return null;
            var nearY = Services.Objects.LocalPlayer?.Position.Y ?? 0;
            return GroundNear(new Vector3(flag.XFloat, nearY, flag.YFloat), 3f, 400f);
        }
    }

    public Vector3? NearestPoint(Vector3 near, float halfXz, float halfY) => GroundNear(near, halfXz, halfY);

    private Vector3? GroundNear(Vector3 near, float halfXz, float halfY)
    {
        var answer = maps.Nearest(near, halfXz, halfY);
        return answer.IsReady ? answer.Value : null;
    }

    public Task<List<Vector3>>? GroundPath(Vector3 from, Vector3 to)
        => maps.FindPath(from, to, TimeSpan.FromSeconds(8)).ContinueWith(t =>
            t.IsCompletedSuccessfully && t.Result is { IsReady: true, Value: { } path } ? path.Corners.ToList() : new List<Vector3>(),
            TaskScheduler.Default);

    /// <summary>Every frame (framework thread), after the activities.</summary>
    public void Tick()
    {
        if (disposed) return;
        try
        {
            TickTrip();
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Provenance's navigation failed");
            End("Provenance's navigation ran into an error (the log has it); stopped.", release: true);
        }
    }

    private void TickTrip()
    {
        if (trip == null) return;
        if (trip.Over)
        {
            End(trip.Failure, release: true);
            return;
        }
        if (!config.Navigation.UseOwn) { End("Provenance's own navigation was switched off.", release: true); return; }
        if (hooks.Fault is { } fault) { End($"Provenance's movement stopped after an error in the game's input ({fault}).", release: true); return; }
        var c = Services.Condition;
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer is not { } me) { End("The character isn't there any more.", release: true); return; }
        if (c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51] || Services.ClientState.TerritoryType != territory)
        { said.Clear(); End("The zone changed.", release: true); return; }
        if (c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78])
        { End("A cutscene started.", release: true); return; }
        if (c[ConditionFlag.Unconscious]) { End("The character was knocked out.", release: true); return; }
        if (hooks.PlayerInput) { End("You moved the character yourself, so the trip stopped.", release: true); return; }

        // The way, once worked out (first, or again after a step aside).
        if (planning is { IsCompleted: true } done)
        {
            planning = null;
            var plan = done.IsCompletedSuccessfully ? done.Result : TripPlan.Fail("Working out the way failed (the log has why).");
            if (!done.IsCompletedSuccessfully) Services.Log.Warning(done.Exception?.InnerException ?? done.Exception, "Planning a trip failed");
            Planned(plan);
        }
        if (trip.Over)
        {
            End(trip.Failure, release: true);
            return;
        }

        // Talking to someone, a menu: the trip waits without input, a minute at most.
        if (c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent])
        {
            hooks.Move = false;
            if (double.IsNaN(occupiedSince)) occupiedSince = Now;
            if (Now - occupiedSince > OccupiedLimit.TotalSeconds) End("The character stayed busy talking to someone; the trip stopped.", release: true);
            return;
        }
        occupiedSince = double.NaN;

        RefreshLegacy();
        var sense = new TripSense(Now, me.Position, me.Rotation, c[ConditionFlag.Mounted], c[ConditionFlag.InFlight], c[ConditionFlag.Diving],
            Busy: c[ConditionFlag.Mounting] || c[ConditionFlag.Mounting71] || c[ConditionFlag.MountOrOrnamentTransition]
                  || c[ConditionFlag.Jumping] || c[ConditionFlag.Jumping61] || c[ConditionFlag.Casting]);
        var order = trip.Tick(sense);
        if (trip.Phase != lastPhase)
        {
            Note($"{lastPhase} -> {trip.Phase} at {Where(me.Position)}");
            lastPhase = trip.Phase;
        }
        if (trip.Over)
        {
            End(trip.Failure, release: true);
            return;
        }
        if (order.Replan) StartPlanning(trip.Request with
        {
            From = me.Position,
            Mounted = sense.Mounted,
            InAir = sense.Flying || sense.Diving,
            Diving = sense.Diving,
        });
        Press(order.Press);
        if (order.Move && !hooked)
        {
            hooks.TurnCamera = config.Navigation.TurnCamera;
            hooks.Enable();
            hooked = true;
        }
        if (hooked && hooks.TurnCamera != config.Navigation.TurnCamera) hooks.CameraSetting(config.Navigation.TurnCamera);
        hooks.Heading = order.Heading;
        hooks.Pitch = order.Pitch;
        hooks.Move = order.Move;
        if (order.Move) ResetIdleTimers();
    }

    private void Planned(TripPlan plan)
    {
        if (trip == null) return;
        if (plan.Failure == null)
        {
            var points = plan.Legs.SelectMany(l => l.Points).ToList();
            maps.Show(points, plan.Legs.Any(l => l.Kind == LegKind.Fly));
            Note($"way: {string.Join(", then ", plan.Legs.Select(l => $"{(l.Kind == LegKind.Fly ? l.Land ? "fly and land" : "fly" : "walk")} {Length(l):0} yalms ({l.Points.Count} corners)"))}"
                 + (plan.MountFirst ? ", mounting first" : "") + (plan.Note.Length > 0 ? $"; {plan.Note}" : ""));
            // A choice the player should know of (the ground for a failed flight map): said in the chat, once a zone visit
            // (every time for the test command).
            if (plan.Note.Length > 0 && (announce || said.Add((territory, plan.Note)))) Services.Chat.Print("[Provenance] " + plan.Note);
        }
        trip.Planned(plan, Now);
    }

    private void StartPlanning(TripRequest request)
    {
        cancel?.Cancel();
        cancel = new CancellationTokenSource();
        var token = cancel.Token;
        var tripMaps = new NavTripMaps(maps);
        planning = Task.Run(() => TripPlanner.Plan(tripMaps, request, token), token);
    }

    /// <summary>Whether the map has a straight walk from a to b (a gate it counts as open, when the way is blocked there).</summary>
    private bool OpenAhead(Vector3 a, Vector3 b)
    {
        var answer = maps.Walkable(a, b);
        return answer.IsReady && answer.Value;
    }

    private static void Press(TripPress press)
    {
        var id = press switch
        {
            TripPress.Mount => MountRoulette,
            TripPress.Jump => Jump,
            TripPress.Dismount => Dismount,
            _ => 0u,
        };
        if (id == 0) return;
        var am = ActionManager.Instance();
        if (am == null) return;
        var status = am->GetActionStatus(ActionType.GeneralAction, id);
        if (status != 0)
        {
            Note($"{press}: the game said no ({status})");
            return;
        }
        am->UseAction(ActionType.GeneralAction, id);
        Note($"{press} pressed");
    }

    /// <summary>The game counts injected movement as no input: while the trip moves the character, its idle timers start over.</summary>
    private static void ResetIdleTimers()
    {
        var ui = UIModule.Instance();
        var timers = ui == null ? null : ui->GetInputTimerModule();
        if (timers == null) return;
        timers->AfkTimer = 0;
        timers->ContentInputTimer = 0;
        timers->InputTimer = 0;
    }

    /// <summary>The "Legacy" movement type, read once a second (the player may change it).</summary>
    private void RefreshLegacy()
    {
        if (sinceLegacy.IsRunning && sinceLegacy.Elapsed < LegacyEvery) return;
        sinceLegacy.Restart();
        hooks.Legacy = Services.GameConfig.TryGet(UiControlOption.MoveMode, out uint mode) && mode == 1;
    }

    /// <summary>The trip ends (with a failure, or none); the hooks are released when asked.</summary>
    private void End(string? failure, bool release)
    {
        cancel?.Cancel();
        cancel = null;
        planning = null;
        if (trip != null)
        {
            if (!trip.Over) trip.Stop(failure ?? "Stopped.");
            var arrived = failure == null && trip.Phase == TripPhase.Done;
            lastOutcome = arrived ? "arrived" : failure ?? "stopped";
            if (failure != null) Failure = failure;
            if (failure != null) Note($"[!] {failure}");
            else if (arrived) Note("arrived");
            if (announce)
            {
                if (arrived) Services.Chat.Print("[Provenance] Arrived.");
                else if (failure != null) Services.Chat.PrintError("[Provenance] " + failure);
            }
            announce = false;
            if (failure == null && !arrived) Failure = null;
            trip = null;
        }
        if (release) Release();
    }

    private void Release()
    {
        hooks.Move = false;
        if (!hooked) return;
        hooks.Disable();
        hooked = false;
    }

    private double Now => clock.Elapsed.TotalSeconds;

    private static float Length(TripLeg leg)
    {
        var sum = 0f;
        for (var i = 1; i < leg.Points.Count; i++) sum += Vector3.Distance(leg.Points[i - 1], leg.Points[i]);
        return sum;
    }

    private static void Note(string text) => DebugLog.Write("nav", text);

    private static string Where(Vector3 p) => $"{p.X:0},{p.Y:0},{p.Z:0}";

    public void Dispose()
    {
        if (disposed) return;
        End(null, release: true);
        disposed = true;
        hooks.Dispose();
    }
}
