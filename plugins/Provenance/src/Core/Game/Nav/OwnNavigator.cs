using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Config;
using Dalamud.Plugin.Ipc;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Provenance's own navigation as trips use it (<see cref="Vnav"/> while the switch is on). The decisions are the
/// <see cref="TripDriver"/>'s; this reads the game for it once a frame, works the way out on the thread pool
/// (<see cref="TripPlanner"/>), presses mount, jump and dismount when the trip asks, hands the heading to the movement
/// hooks (<see cref="MoveHooks"/>) and resets the idle timers on frames our input really moved the character. With no trip
/// the hooks are off. The zone's links from the shipped table (lifts, ferries, shards, cosmoliners, a ward's other half)
/// go to the planner once their conditions are read here (quests done, the shard attuned, the holder there when it is
/// near), and a link on the way is taken by a <see cref="LinkTaker"/>; one that fails is not used again this session.
/// Framework thread only. While it runs, other plugins can ask <c>Provenance.Nav.IsRunning</c>.
/// </summary>
internal sealed unsafe class OwnNavigator : INavigator, IDisposable
{
    public const string RunningIpc = "Provenance.Nav.IsRunning";
    private const uint MountRoulette = 9, Jump = 2, Dismount = 23;
    /// <summary>MoveTo arrives this near.</summary>
    private const float MoveToRange = 0.6f;
    /// <summary>"Ready" when the ground this far round the character is built.</summary>
    private const float ReadyAround = 16f;
    private static readonly TimeSpan LegacyEvery = TimeSpan.FromSeconds(1);
    /// <summary>Whether vnavmesh moves the character too is asked this often during a trip.</summary>
    private static readonly TimeSpan OtherEvery = TimeSpan.FromSeconds(0.5);
    /// <summary>A link's holder this near the character must be in the object table, or the link isn't offered (a quest NPC, a Cosmic stage not reached).</summary>
    private const float HolderSeenWithin = 50f;
    /// <summary>The holder counts as there this near where the table puts it.</summary>
    private const float HolderWithin = 6f;

    private readonly Configuration config;
    private readonly NavMaps maps;
    private readonly MoveHooks hooks = new();
    private readonly TripDriver driver;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Stopwatch sinceLegacy = new();
    private readonly Stopwatch sinceOther = new();
    /// <summary>Notes already said in the chat, by zone.</summary>
    private readonly HashSet<(uint, string)> said = new();
    private readonly ICallGateProvider<bool>? running;
    private Task<TripPlan>? planning;
    private CancellationTokenSource? cancel;
    private bool announce;
    private bool otherRunning;
    private string lastNote = "";
    private TripPhase lastPhase;
    private string lastOutcome = "none yet";
    private bool disposed;
    private LinkTable? linkTable;
    private bool linkTableTried;
    private uint linksZone = uint.MaxValue;
    private IReadOnlyList<NavLink> zoneLinks = Array.Empty<NavLink>();
    /// <summary>Links that failed this session: never offered again until the plugin starts afresh.</summary>
    private readonly HashSet<uint> badLinks = new();
    private LinkTaker? taker;

    public OwnNavigator(Configuration config, NavMaps maps)
    {
        this.config = config;
        this.maps = maps;
        driver = new TripDriver(OpenAhead, Environment.TickCount);
        try
        {
            running = Services.PluginInterface.GetIpcProvider<bool>(RunningIpc);
            running.RegisterFunc(() => driver.Busy);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Couldn't offer {Name}", RunningIpc);
        }
    }

    /// <summary>The player stopped a trip (moved the character, or asked): the activity it served stops too.</summary>
    public event Action<NavFailure>? StoppedByPlayer;

    public string Name => "Provenance's navigation";
    public string Owner => "Provenance's";
    public string MapName => "Provenance's map";

    public bool Available => !disposed;

    /// <summary>The ground round the character is built (a path waits a bounded time for the rest).</summary>
    public bool Ready
        => maps.Progress.Phase is MapPhase.Building or MapPhase.Ready
           && Services.Objects.LocalPlayer is { } me && maps.BuiltAround(me.Position, ReadyAround);

    public float BuildProgress => maps.Progress.Phase is MapPhase.Ready ? 1f : maps.Progress.Percent / 100f;

    public bool Busy => driver.Busy;

    public bool Pathfinding => driver.Pathfinding;

    public NavFailure? Failure => driver.Failure;

    /// <summary>Why the character can't be moved at all (the movement hooks weren't found), or null: also known before any trip once <c>/prov selfcheck</c> ran.</summary>
    public string? MoveFailure => hooks.Failure;

    /// <summary>For <c>/prov selfcheck</c>: the movement hooks' patterns and hooks.</summary>
    public IEnumerable<Logic.Diagnostics.CheckItem> SelfCheck() => hooks.SelfCheck();

    public NavShort? Short => driver.Short;

    /// <summary>One line for the bug report: the movement hooks, the camera setting, the trip now or how the last one ended.</summary>
    public string Report(bool turnCamera)
        => $"Own movement: hooks {(hooks.Ready ? "found" : hooks.Failure != null ? "missing" : "not set up yet")}{(hooks.Ready && !hooks.HasCamera ? ", no camera hook" : "")}, "
           + $"camera turning {(turnCamera ? "on" : "off")}; trip: {(driver.Trip is { Over: false } t ? t.Phase.ToString() : "none")}; last: {lastOutcome}";

    public bool MoveTo(Vector3 destination, bool fly, bool mayMount = true) => Go(destination, fly, MoveToRange, mayMount, announce: false);

    public bool MoveCloseTo(Vector3 destination, bool fly, float range, bool mayMount = true)
        => Go(destination, fly, MathF.Max(range, 0.5f), mayMount, announce: false);

    /// <summary>
    /// A trip (the one going on carries on when it goes there already, or takes the new goal when it moved a little).
    /// False when it can't start now, with <see cref="Failure"/>.
    /// </summary>
    /// <param name="mayMount">It may mount up where the zone allows: false for a trip that carries something a mount would drop, or chases an enemy.</param>
    public bool Go(Vector3 to, bool mayFly, float range, bool mayMount, bool announce)
    {
        if (disposed) return false;
        if (Services.Objects.LocalPlayer is not { } me)
        {
            End(new NavFailure("The character isn't there.", Retryable: true));
            return false;
        }
        if (!hooks.Ensure())
        {
            End(new NavFailure(hooks.Failure ?? "Provenance's movement isn't available."));
            return false;
        }
        var state = State();
        var zone = Services.ClientState.TerritoryType;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(zone);
        var request = new TripRequest(me.Position, to, range,
            MayFly: mayFly && (state.Flying || state.Diving || Travel.MayFlyHere()),
            MayMount: mayMount && (row?.Mount ?? false),
            Mounted: state.Mounted, Flying: state.Flying, Diving: state.Diving);
        // A cast refuses only a new trip: the one going on may be casting its own mount.
        var (result, plan) = driver.Go(request, zone, Now, Refusal(starting: !driver.Busy));
        switch (result)
        {
            case GoResult.Refused:
                Release();
                Note($"[!] not moving to {NavText.Where(to)}: {driver.Failure?.Text}");
                return false;
            case GoResult.Same:
            case GoResult.AsCloseAsItGets:
                return true;
            case GoResult.Retargeted:
                Note($"new goal {NavText.Where(to)}; working out the way while moving");
                break;
            default:
                if (zone != saidZone) said.Clear();
                saidZone = zone;
                this.announce = announce;
                lastNote = "";
                lastPhase = TripPhase.Planning;
                Note($"trip to {NavText.Where(to)} from {NavText.Where(me.Position)} ({Vector3.Distance(me.Position, to):0} yalms, within {range:0.#}"
                     + $"{(request.MayFly ? ", may fly" : "")}{(request.MayMount ? ", may mount" : "")}{(state.Mounted ? ", mounted" : "")}{(request.InAir ? ", in the air" : "")})");
                break;
        }
        if (plan != null) StartPlanning(plan);
        return true;
    }

    private uint saidZone;

    /// <summary>Stops the trip; the last failure stays as it was.</summary>
    public void Stop()
    {
        if (driver.Busy) Note("stopped");
        CancelPlanning();
        driver.Stop(now: Now);
        Release();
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

    /// <summary>The nearest walkable point of ground joined to where the character stands (a closed pocket is passed over).</summary>
    private Vector3? GroundNear(Vector3 near, float halfXz, float halfY)
    {
        var answer = Services.Objects.LocalPlayer is { } me
            ? maps.NearestJoined(near, halfXz, halfY, me.Position)
            : maps.Nearest(near, halfXz, halfY);
        return answer.IsReady ? answer.Value : null;
    }

    public Task<List<Vector3>>? GroundPath(Vector3 from, Vector3 to)
        => maps.FindPath(from, to, TimeSpan.FromSeconds(8)).ContinueWith(t =>
            t.IsCompletedSuccessfully && t.Result is { IsReady: true, Value: { } path } ? path.Corners.ToList() : new List<Vector3>(),
            TaskScheduler.Default);

    /// <summary>Every frame (framework thread), in a try of its own.</summary>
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
            End(new NavFailure("Provenance's navigation ran into an error (the log has it); stopped."));
        }
    }

    private void TickTrip()
    {
        if (planning is { IsCompleted: true } done)
        {
            planning = null;
            var plan = done.IsCompletedSuccessfully ? done.Result : TripPlan.Fail("Working out the way failed (the log has why).");
            if (!done.IsCompletedSuccessfully) Services.Log.Warning(done.Exception?.InnerException ?? done.Exception, "Planning a trip failed");
            Planned(plan);
        }

        var order = driver.Tick(World());
        if (order.Take is { } link) TakeLink(link);
        else taker = null;
        if (driver.Trip is { } trip)
        {
            if (trip.Phase != lastPhase)
            {
                Note($"{lastPhase} -> {trip.Phase}");
                lastPhase = trip.Phase;
            }
            if (trip.Note.Length > 0 && trip.Note != lastNote)
            {
                lastNote = trip.Note;
                Say(trip.Note);
            }
        }
        if (order.Plan is { } again) StartPlanning(again);

        if (order.Hooks)
        {
            if (!hooks.Active) hooks.Enable(config.Navigation.TurnCamera);
            hooks.Camera(config.Navigation.TurnCamera);
            hooks.Steer(order.Move, order.Heading, order.Pitch);
        }
        else Release();
        Press(order.Press);
        if (order.ResetIdle) ResetIdleTimers();

        if (driver.TakeEnd() is { } end)
        {
            CancelPlanning();
            var shortBy = end.ShortBy > 0 ? $" as close as the map gets; the goal itself is out of reach, {end.ShortBy:0.0} yalms on" : "";
            lastOutcome = end.Arrived ? "arrived" + shortBy : end.Failure!.Text;
            Note(end.Arrived ? "arrived" + shortBy : $"[!] {end.Failure!.Text}{(end.Failure.Retryable ? " (passing)" : "")}");
            if (announce)
            {
                if (end.Arrived) Services.Chat.Print("[Provenance] Arrived.");
                else Services.Chat.PrintError("[Provenance] " + end.Failure!.Text);
            }
            announce = false;
            if (end.Failure is { ByPlayer: true } mine) StoppedByPlayer?.Invoke(mine);
        }
    }

    /// <summary>A link on the way: taken by its taker, frame by frame, until it says how it went.</summary>
    private void TakeLink(NavLink link)
    {
        if (taker == null || !ReferenceEquals(taker.Link, link))
        {
            taker = new LinkTaker(link, Now, Services.Objects.LocalPlayer?.Position ?? link.From);
            Note($"taking {link}");
        }
        var step = taker.Tick(Now);
        if (step.Done)
        {
            taker = null;
            Note($"took {link.What}");
            driver.LinkTaken(Now, Services.Objects.LocalPlayer?.Position);
        }
        else if (step.Failure != null)
        {
            taker = null;
            badLinks.Add(link.Id);
            Note($"[!] {step.Failure} ({link}); not used again this session");
            driver.LinkFailed(step.Failure, Now);
        }
    }

    /// <summary>The zone's links usable now (framework thread): not failed this session, quests done, the shard left from attuned, the holder there when it is near.</summary>
    private IReadOnlyList<NavLink> UsableLinks(uint zone, Vector3 me)
    {
        var all = LinksOf(zone);
        if (all.Count == 0) return all;
        var ui = UIState.Instance();
        var holders = new List<(ObjectKind Kind, uint Id, Vector3 At)>();
        foreach (var o in Services.Objects)
            if (o.IsTargetable && o.ObjectKind is ObjectKind.EventNpc or ObjectKind.EventObj or ObjectKind.Aetheryte) holders.Add((o.ObjectKind, o.BaseId, o.Position));
        var usable = new List<NavLink>(all.Count);
        foreach (var l in all)
        {
            if (badLinks.Contains(l.Id)) continue;
            if (l.Quests.Any(q => !QuestManager.IsQuestComplete(q))) continue;
            if (l.Kind == LinkTableKind.Shard && (ui == null || !ui->IsAetheryteUnlocked(l.FromStop))) continue;
            if (Vector3.Distance(me, l.From) <= HolderSeenWithin && !holders.Any(h => Holds(h.Kind, h.Id, l.Holder) && Vector3.Distance(h.At, l.From) <= HolderWithin)) continue;
            usable.Add(l);
        }
        return usable;
    }

    private static bool Holds(ObjectKind kind, uint id, LinkHolder holder) => holder.Type switch
    {
        LinkTrigger.Npc => kind == ObjectKind.EventNpc && id == holder.Id,
        LinkTrigger.Object => kind == ObjectKind.EventObj && id == holder.Id,
        // A town's shard is an event object of its own id: any crystal at the spot.
        _ => kind is ObjectKind.Aetheryte or ObjectKind.EventObj,
    };

    /// <summary>The zone's links from the shipped table (read once; a table that can't be read gives none, logged).</summary>
    private IReadOnlyList<NavLink> LinksOf(uint zone)
    {
        if (zone == linksZone) return zoneLinks;
        if (!linkTableTried)
        {
            linkTableTried = true;
            try
            {
                using var stream = typeof(OwnNavigator).Assembly.GetManifestResourceStream("Provenance.Resources.links.json")
                                   ?? throw new System.IO.InvalidDataException("links.json isn't in the plugin");
                linkTable = LinkTable.Read(stream);
            }
            catch (Exception e)
            {
                Services.Log.Warning(e, "The zones' links (links.json) couldn't be read; Provenance's navigation takes no lifts, ferries or shards");
            }
        }
        linksZone = zone;
        zoneLinks = linkTable == null ? Array.Empty<NavLink>() : ZoneLinks.Of(linkTable, zone);
        return zoneLinks;
    }

    /// <summary>The game as the driver needs it, read once.</summary>
    private NavWorld World()
    {
        var c = Services.Condition;
        var me = Services.Objects.LocalPlayer;
        var state = State();
        RefreshLegacy();
        var sense = new TripSense(Now, me?.Position ?? Vector3.Zero, me?.Rotation ?? 0, state.Mounted, state.Flying, state.Diving,
            Busy: c[ConditionFlag.Mounting] || c[ConditionFlag.Mounting71] || c[ConditionFlag.MountOrOrnamentTransition]
                  || c[ConditionFlag.Jumping] || c[ConditionFlag.Jumping61] || c[ConditionFlag.Casting]);
        var frame = MoveHooks.Frame;
        return new NavWorld(sense, Services.ClientState.TerritoryType,
            SwitchOn: config.Navigation.UseOwn,
            HookFault: hooks.Fault != null,
            Present: Services.ClientState.IsLoggedIn && me != null,
            Loading: c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51],
            Cutscene: c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78],
            KnockedOut: c[ConditionFlag.Unconscious],
            Talking: c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent],
            Casting: c[ConditionFlag.Casting],
            Refusal: Refusal(starting: false),
            Input: hooks.Active ? hooks.Input : InputSeen.None,
            OtherNavigator: OtherNavigatorRuns(),
            InjectedLastFrame: hooks.Active && frame - hooks.InjectedFrame <= 1);
    }

    /// <summary>Mounted, flying, diving: one read of the game's conditions.</summary>
    private static (bool Mounted, bool Flying, bool Diving) State()
    {
        var c = Services.Condition;
        return (c[ConditionFlag.Mounted], c[ConditionFlag.InFlight], c[ConditionFlag.Diving]);
    }

    /// <summary>Why navigation doesn't move the character now, or null. <paramref name="starting"/>: also not during a cast.</summary>
    private NavFailure? Refusal(bool starting)
    {
        var c = Services.Condition;
        if (Services.ClientState.IsPvP) return new NavFailure("Provenance's navigation doesn't move the character in PvP.");
        if ((c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95]) && maps.Progress.Phase == MapPhase.NotMapped)
            return new NavFailure("Provenance's navigation doesn't move the character in duties.");
        if (c[ConditionFlag.Crafting] || c[ConditionFlag.ExecutingCraftingAction] || c[ConditionFlag.PreparingToCraft])
            return new NavFailure("The character is crafting; it moves once that's done.", Retryable: true);
        if (c[ConditionFlag.Gathering] || c[ConditionFlag.ExecutingGatheringAction])
            return new NavFailure("The character is gathering; it moves once that's done.", Retryable: true);
        if (c[ConditionFlag.Fishing]) return new NavFailure("The character is fishing; it moves once that's done.", Retryable: true);
        if (starting && c[ConditionFlag.Casting]) return new NavFailure("The character is casting; it moves once that's done.", Retryable: true);
        return null;
    }

    /// <summary>vnavmesh moving the character as well (its IPC, while it is loaded; asked twice a second during a trip).</summary>
    private bool OtherNavigatorRuns()
    {
        if (!driver.Busy)
        {
            otherRunning = false;
            return false;
        }
        if (sinceOther.IsRunning && sinceOther.Elapsed < OtherEvery) return otherRunning;
        sinceOther.Restart();
        otherRunning = Ipc.IsLoaded(Vnavmesh.InternalName) && Ipc.Func("vnavmesh.Path.IsRunning", false);
        return otherRunning;
    }

    private void Planned(TripPlan plan)
    {
        if (plan.Failure == null)
        {
            maps.Show(plan.Legs.Where(l => l.Kind != LegKind.Link).SelectMany(l => l.Points).ToList(), plan.Legs.Any(l => l.Kind == LegKind.Fly));
            Note($"way: {string.Join(", then ", plan.Legs.Select(l => l.Link is { } link ? $"take {link}" : $"{(l.Kind == LegKind.Fly ? l.Land ? "fly and land" : "fly" : "walk")} {l.Length:0} yalms ({l.Points.Count} corners)"))}"
                 + (plan.MountFirst ? ", mounting first" : "") + (plan.Note.Length > 0 ? $"; {plan.Note}" : ""));
            if (plan.Note.Length > 0) Say(plan.Note);
        }
        driver.Planned(plan, Now);
        if (driver.Trip is { TimeLimit: > 0 } trip && plan.Failure == null) Note($"time limit {trip.TimeLimit:0} s");
        if (plan.Failure == null && driver.Trip is { WayEnd: { } end } t && Vector3.Distance(end, t.Request.To) is var off and > 1f)
            Note($"the way ends {off:0.0} yalms from the goal itself, as near as the map's ground reaches");
    }

    /// <summary>A choice the player should know of: in the chat once a zone visit (every time for the test command).</summary>
    private void Say(string note)
    {
        if (announce || said.Add((saidZone, note))) Services.Chat.Print("[Provenance] " + note);
    }

    private void StartPlanning(TripRequest request)
    {
        CancelPlanning();
        cancel = new CancellationTokenSource();
        var token = cancel.Token;
        var tripMaps = new NavTripMaps(maps);
        // The links' conditions are read here, on the framework thread; the planner only gets plain data.
        var links = UsableLinks(Services.ClientState.TerritoryType, request.From);
        planning = Task.Run(() => TripPlanner.Plan(tripMaps, request, token, links), token);
    }

    private void CancelPlanning()
    {
        cancel?.Cancel();
        cancel = null;
        planning = null;
        taker = null;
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

    /// <summary>The game counts injected movement as no input: on frames our input moved the character, its idle timers start over.</summary>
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

    /// <summary>The trip ends with a reason; the hooks are off.</summary>
    private void End(NavFailure why)
    {
        CancelPlanning();
        driver.Stop(why, Now);
        Release();
        if (driver.TakeEnd() is { } end) lastOutcome = end.Failure?.Text ?? "arrived";
    }

    private void Release() => hooks.Disable();

    private double Now => clock.Elapsed.TotalSeconds;

    private static void Note(string text) => DebugLog.Write("nav", text);

    public void Dispose()
    {
        if (disposed) return;
        CancelPlanning();
        driver.Stop(now: Now);
        disposed = true;
        hooks.Dispose();
        try { running?.UnregisterFunc(); }
        catch (Exception e) { Services.Log.Warning(e, "Couldn't withdraw {Name}", RunningIpc); }
    }
}
