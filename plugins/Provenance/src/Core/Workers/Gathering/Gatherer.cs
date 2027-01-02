using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using BGCollisionModule = FFXIVClientStructs.FFXIV.Common.Component.BGCollision.BGCollisionModule;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Timing;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Gathering;

/// <summary>
/// Where to look for a node the shipped node data doesn't have: an allied society's quest-only node, whose gathering
/// points the sheets place in no zone (territory 1). The zone, the centre and radius of the spawn area (the quest's map
/// marker, else the game's exported gathering area), the gathering point base whose points spawn there, and the class
/// that gathers it.
/// </summary>
internal sealed record GatherArea(uint Territory, Vector3 Centre, float Radius, uint PointBase, uint ClassJob, uint PointId = 0);

/// <summary>A visit to a chosen node group, with the first known position to approach.</summary>
internal sealed record GatherVisit(uint BaseId, uint Territory, Vector3 Position, bool MaximumCollectability, DateTimeOffset? OpensAt);

/// <summary>
/// Provenance's own gathering (replacing GatherBuddy Reborn's auto-gather): picks the next node for
/// what the order still needs, changes into the gatherer's gearset, travels there (teleport, aethernet,
/// mount, fly), finds the node among its known spawn spots, opens it and works the gathering window
/// with the rotation solver (or the collectable rotation), always to the end of the node. Between nodes
/// it extracts materia and reduces spare collectables. Fishing is not handled here.
/// The approach follows GatherBuddy Reborn's AutoGather (Apache-2.0). Framework thread.
/// </summary>
internal sealed unsafe class Gatherer
{
    private enum Step { Idle, Paused, Choose, Gear, Buffs, CompareSpots, Travel, Approach, Interact, Upkeep }

    private const uint LandOrDismount = 23;
    /// <summary>A node this close counts as the one at this spot; the last yalms are walked.</summary>
    private const float NodeHere = TimedNodeWindows.NodeHere;
    /// <summary>Walks on foot to the node before opening it from wherever the walks ended.</summary>
    private const int ApproachWalks = 2;
    /// <summary>
    /// Clicks on a node before it is given up: two from the mount (then it lands), and what the steps after a refusal leave (a click
    /// after each of their two steps, and once more off the mount).
    /// </summary>
    private const int OpenClicks = 6;
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly Travel travel = new();
    private readonly InstanceTrip instanceTrip;
    private readonly TimedNodeGear timedGear = new();
    public TimedNodeWindows TimedWindows { get; } = new();
    private DateTimeOffset? rareOpenedAt;
    private bool lastRareSwing;
    private readonly HashSet<uint> rareSlotsTried = new();
    private uint rotationItem;
    private readonly Upkeep upkeep;
    private List<GatherTarget> targets = new();
    private Func<GatherTarget, int> left = _ => 0;
    private Func<IReadOnlySet<uint>> neededCollectables = () => new HashSet<uint>();
    private GatherVisit? visit;
    private GatheringOffer? offered;
    private (GatheringOffer Offer, uint Item)? extra;
    public bool VisitEnded { get; private set; }
    /// <summary>The last swing of a node that opens once was made since <see cref="Begin"/>, and the node has closed.</summary>
    public bool UsedUp { get; private set; }
    /// <summary>The visit failed because the item's slot never showed in the open window.</summary>
    public bool SlotMissing { get; private set; }
    /// <summary>Targets gathered at an area of their own (quest-only nodes), by item.</summary>
    private Dictionary<uint, GatherArea> areas = new();
    /// <summary>The area of the node chosen, when it's one of those (null for nodes the node data knows).</summary>
    private GatherArea? area;
    /// <summary>Times every search spot of the area was looked at without a node in view.</summary>
    private int areaRounds;
    /// <summary>Rounds of the area's spots without finding a node before the gatherer gives up.</summary>
    private const int AreaRounds = 2;

    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime stepSince;
    private GatherTarget? current;
    private GatherPoint? node;
    /// <summary>All GatheringPoint rows of the chosen node (base): the node spawns at one of them at a time.</summary>
    private HashSet<uint> nodePoints = new();
    private Dictionary<uint, int> sharedPoints = [];
    private NodeTourAsk? nodeTimes;
    /// <summary>The spot flown to turned out empty in the air: the trip goes on that way until it is given the next one (<see cref="NextSpotInFlight"/>).</summary>
    private bool flyingOn;
    /// <summary>Where the character was as the spots began to be compared in flight: at that speed it is long past there once they are.</summary>
    private Vector3? comparedFrom;
    /// <summary>The trip under way ends at a varied spot beside its node, not at a recorded stand.</summary>
    private bool endsBeside;
    private readonly GatheringSpotSearch spotSearch = new();
    /// <summary>Node groups (bases) given up on for a while: no landing next to the node, or it won't open.</summary>
    private readonly Dictionary<uint, DateTime> givenUp = new();
    private static readonly TimeSpan GiveUpFor = TimeSpan.FromMinutes(10);
    /// <summary>Items with no node to go to now because theirs were given up on, and when the first is tried again.</summary>
    private Dictionary<uint, DateTime> resting = [];
    /// <summary>Crystals of which the next swing wouldn't fit any more: how many were held then.</summary>
    private readonly Dictionary<uint, int> fullAt = [];
    private const int MostCrystals = 9999;
    /// <summary>Give-ups in a row per node group; at <see cref="MaxGiveUps"/> the group is dropped for the run.</summary>
    private readonly Dictionary<uint, int> giveUps = new();
    private const int MaxGiveUps = 3;
    /// <summary>Node groups dropped for the rest of the run: they couldn't be reached, landed at or opened again and again.</summary>
    private readonly HashSet<uint> abandoned = new();
    /// <summary>Items dropped at a node group: every known spot of theirs reached and empty, until the group's node moves.</summary>
    private readonly GatheringDrops drops = new();
    private readonly NodeRevival revival = new();
    /// <summary>
    /// The node chosen is one of the group's others, gathered only so that the current item's used-up node comes back
    /// (<see cref="NodeRevival"/>); <see cref="nodePoints"/> are theirs then. Decided at each choice.
    /// </summary>
    private bool reviving;
    private readonly ChoiceOnArrival onArrival = new();
    private GatheringSpot spot;
    private (ulong Id, GatheringSpot Spot)? liveDestination;
    /// <summary>The air check of the trip under way (one per trip to a spot; see <see cref="CheckFromAir"/>).</summary>
    private AirCheck? air;
    private TimedLanding? timedLanding;
    /// <summary>Since when the object table has been usable on this trip's side of the last loading screen; null while it isn't.</summary>
    private DateTime? airSettledSince;
    private DateTime airLastLook;
    private uint airLoads;
    private readonly SampleLimit rangeSamples = new(TimeSpan.FromSeconds(5));
    private int interactTries;
    /// <summary>When the first try to open the node at this visit was made (not counting a wait for GP); null before.</summary>
    private DateTime? openingSince;
    /// <summary>
    /// Opening a node gets this long from the first try (starting value): the steps after a refusal send no click while they walk,
    /// so the count of clicks alone doesn't bound a step that keeps waiting.
    /// </summary>
    private static readonly TimeSpan OpenFor = TimeSpan.FromSeconds(30);
    private int approachWalks;
    /// <summary>Opening from the mount failed: land before trying again.</summary>
    private bool mustLand;
    /// <summary>The landing is only to drink a cordial (opening from the mount would work).</summary>
    private bool landingForCordial;
    /// <summary>Landing for a cordial failed at this node: wait for the GP instead.</summary>
    private bool noCordialThisVisit;
    private WorkerLanding landing;
    private bool wasOnNode;
    private Vector3 lastNodePosition;
    /// <summary>The node object last opened (its game object id).</summary>
    private ulong lastNodeObject;
    /// <summary>Its gathering point.</summary>
    private uint lastNodePoint;
    /// <summary>How many of the current item the bags held when the node opened.</summary>
    private int itemsAtOpen;
    /// <summary>
    /// Node objects to leave alone until a moment: the one just gathered (it stays targetable for a moment while it
    /// despawns, and opening it again fails), and one that wouldn't open.
    /// </summary>
    private readonly Dictionary<ulong, DateTime> skipNodes = new();
    private static readonly TimeSpan JustGathered = TimeSpan.FromSeconds(20);

    // Inside a node
    private IEnumerator<GatherAction>? plan;
    private Task<IReadOnlyList<GatherAction>>? solving;
    /// <summary>The gathers left on the node when it was last looked at; below zero before that.</summary>
    private int lastIntegrity;
    private readonly NodeStall stall = new();
    /// <summary>A node that no longer reacts is being left: the way out, and what to say once its window is closed.</summary>
    private (GatheringDeparture Way, string Why)? leaving;
    private bool luckUsed;
    private bool collectableFull;

    public Gatherer(CoreContext core, Action<string, bool> log, bool automaticReduction = true)
    {
        this.core = core;
        this.log = log;
        instanceTrip = new InstanceTrip(core);
        upkeep = new Upkeep(core, log, automaticReduction);
    }

    public string Status { get; private set; } = "";

    /// <summary>
    /// Collectability to aim for when the gathering window shows no tiers for an item (0: none). Custom deliveries set
    /// it; the order run never does.
    /// </summary>
    public Func<uint, int>? FallbackCollectability { get; set; }
    /// <summary>Sample the chosen item's yield before working its slot. Zero ends the current observation.</summary>
    public Action<uint?>? ObserveGatheringSlot { get; set; }
    public Action<uint, CollectableState>? ObserveCollectability { get; set; }
    /// <summary>Why the gatherer gave up (a missing gearset, nothing reachable); the run stops on it.</summary>
    public string? Failure { get; private set; }
    /// <summary>Nothing can be gathered right now (only closed timed nodes, or nothing reachable).</summary>
    public bool Waiting { get; private set; }
    /// <summary>Waiting only because the nodes left were given up on for a while (not a timed window).</summary>
    public bool WaitingToRetry { get; private set; }
    /// <summary>A pinned visit is at rest with no node in sight or interaction under way.</summary>
    public bool WaitingAtEmptySite => visit != null && area == null && step == Step.Travel && travel.Current == Travel.State.Arrived
        && node is { Timed: true } timed && ObjectsReady(timed.TerritoryId) && !NodeUnderWay && !NodeWindowOpen
        && TimedLanding.MayLeave(AirCheck.WindowAge(timed.Mask, GameState.ScheduleNow), timedLanding?.LandedFor(DateTime.UtcNow),
            otherSpotsLeft: spotSearch.Remaining(SearchSpots(current!.Value.ItemId, timed), null).Any(s => s.Key != spot.Key), timed.OncePerWindow)
        && LiveNode(includeSkipped: true) == null;
    public bool Running => step is not (Step.Idle or Step.Paused);
    public bool OnNode => Services.Condition[ConditionFlag.Gathering];
    public bool NodeWindowOpen => OnNode || Interact.IsOpen("Gathering") || Interact.IsOpen("GatheringMasterpiece");
    public bool ProtectManualNodes { get; init; }
    /// <summary>Slots the host's plan still fills: materia leaves them free.</summary>
    public Func<int>? SlotsSpokenFor { init => upkeep.SlotsSpokenFor = value; }
    public bool NeedsReview { get; private set; }
    public bool OwnsNode => interaction.Confirmed;
    private GatheringClick lastClick;
    /// <summary>The item clicked at the gatherer's own node a moment ago, or 0.</summary>
    public uint ClickedItem => lastClick.OwnedItem(DateTime.UtcNow, OwnsNode, extra?.Item);
    /// <summary>The item the gatherer chose last (0 before its first choice), for the run to say why it gathers that one.</summary>
    public uint CurrentItem => extra?.Item ?? current?.ItemId ?? 0;

    public void ObserveVisitClick()
    {
        if (!lastClick.Watching || ClickedItem == 0) return;
        lastClick = lastClick.Observe(Services.Condition[ConditionFlag.ExecutingGatheringAction],
            OnNode ? GatheringWindow.Open()?.Integrity : null, DateTime.UtcNow);
    }

    // The notebook can credit a completed swing after its output claim has ended.
    private bool RecentSwing => lastClick.Item == CurrentItem && DateTime.UtcNow <= lastClick.Until;

    // A follow-up never becomes a travel target. The original, confirmed window must still be there.
    public GatheringOffer? OtherDiscoveries => Running && wasOnNode && OnNode && leaving == null && RecentSwing
        && interaction.Confirmed ? offered : null;

    // The last swing can close the window before the game publishes the notebook entry.
    // An expired or closed window never grants permission to interact or to claim items.
    public bool AwaitingVisitResult => OtherDiscoveries != null || (visit != null && wasOnNode && !OnNode && RecentSwing);

    public bool ContinueVisit(uint item)
    {
        if (OtherDiscoveries is not { } available || !available.Items.Contains(item) || !RoomForDiscovery) return false;
        extra = (available, item);
        offered = null;
        return true;
    }
    private bool RoomForDiscovery => Stock.FreeSlots() > core.Config.Security.MinFreeSlots + 1;
    public bool OpeningNode => interaction.PendingUntil > DateTimeOffset.UtcNow || (OwnsNode && !OnNode && NodeWindowOpen);
    /// <summary>At a node, or one it clicked is still opening or closing: a pause waits for the end of that.</summary>
    public bool NodeUnderWay => OnNode || OpeningNode || leaving != null;
    private GatheringInteraction interaction = new();
    /// <summary>Items the gatherer can't get anywhere (no known nodes, level, folklore, zone).</summary>
    public IReadOnlyCollection<uint> Unreachable => unreachable;
    /// <summary>Every node of the item was given up on for a while: nothing to gather for it until the first is tried again.</summary>
    public bool Resting(uint item) => resting.TryGetValue(item, out var until) && DateTime.UtcNow < until;
    private bool CarriesNoMore(uint item) => Items.IsCrystal(item) && GameState.BagCount(item) >= fullAt.GetValueOrDefault(item, MostCrystals);
    private readonly HashSet<uint> unreachable = new();
    /// <summary>When the gatherer failed because every item still needed is out of reach: those items. Empty otherwise.</summary>
    public IReadOnlyCollection<uint> FailedItems { get; private set; } = [];
    /// <summary>Those of <see cref="FailedItems"/> worth another try later: their node was found used up, or was given up for <see cref="GiveUpFor"/>.</summary>
    public IReadOnlyCollection<uint> TryAgain { get; private set; } = [];
    /// <summary>Items dropped at a node group because their node stayed gone: it comes back in time.</summary>
    public IEnumerable<uint> Dropped => drops.Items;
    /// <summary>
    /// With other work to turn to: fail with <see cref="TryAgain"/> rather than stand here until a node that was given up may be tried again.
    /// </summary>
    public bool LeaveRatherThanRetry { get; set; }
    /// <summary>Why a node was last given up.</summary>
    private string lastGiveUp = "";

    private GameCatalog Catalog => core.Plans.Catalog!;
    private Func<IReadOnlySet<uint>> reduceNow = () => new HashSet<uint>();

    /// <summary>Why the collectables gathered for reduction can't be reduced now (see <see cref="Upkeep.ReduceBlocked"/>).</summary>
    public string? ReduceBlocked => upkeep.ReduceBlocked;

    /// <summary>What the gatherer is doing and knows, line by line, for a bug report.</summary>
    public IEnumerable<string> Describe()
    {
        var now = DateTime.UtcNow;
        yield return $"step {step}, status \"{Status}\", waiting {Waiting}, waiting to retry {WaitingToRetry}, on a node {OnNode}";
        if (current is { } t) yield return $"target: {Catalog.ItemName(t.ItemId)} ({t.ItemId}), {t.Supply}, {left(t)} left";
        if (node is { } n)
        {
            yield return $"node group (base) {n.BaseId}, territory {n.TerritoryId}, {(n.Timed ? "timed" : "regular")}, level {n.Level}, points {string.Join(",", nodePoints)}";
            if (current is { } c)
                foreach (var s in SearchSpots(c.ItemId, n))
                {
                    var visited = ConfirmEmptySite ? TimedWindows.WasEmpty(n, s, GameState.ScheduleNow) : spotSearch.Visited(s);
                    yield return $"  spawn spot: point {s.Point} at {s.At.X:0.0}, {s.At.Y:0.0}, {s.At.Z:0.0}{(visited ? " (visited)" : "")}";
                }
            yield return $"spot travelled to: {spot.At.X:0.0}, {spot.At.Y:0.0}, {spot.At.Z:0.0}{(reviving ? " (another node of the group, to bring the item's own back)" : "")}";
        }
        if (area is { } a)
            yield return $"area: territory {a.Territory}, centre {a.Centre.X:0.0}, {a.Centre.Z:0.0}, radius {a.Radius:0}, point base {a.PointBase}, class {a.ClassJob}, rounds without a node {areaRounds}";
        yield return "targets: " + string.Join("; ", targets.Select(x => $"{Catalog.ItemName(x.ItemId)} ({x.ItemId}) {x.Supply}, {left(x)} left"));
        foreach (var (group, until) in givenUp.Where(kv => kv.Value > now)) yield return $"group {group} given up until {until.ToLocalTime():HH:mm:ss}";
        if (abandoned.Count > 0) yield return "groups dropped for the run: " + string.Join(", ", abandoned);
        foreach (var (id, until) in skipNodes.Where(kv => kv.Value > now)) yield return $"node object {id:X} left alone until {until.ToLocalTime():HH:mm:ss}";
        if (unreachable.Count > 0) yield return "unreachable: " + string.Join(", ", unreachable.Select(id => $"{Catalog.ItemName(id)} ({id})"));
        if (upkeep.Busy) yield return "upkeep: " + upkeep.Status;
        if (ReduceBlocked is { } blocked) yield return "reduction blocked: " + blocked;
    }

    /// <summary>Extracting materia or reducing collectables right now (its windows open).</summary>
    public bool UpkeepBusy => upkeep.Busy;
    public string? TakeRepairProblem() => upkeep.TakeRepairProblem();
    /// <summary>Extracting materia right now: the bags change under it, and it keeps above the free-slot limit itself.</summary>
    public bool ExtractingMateria => upkeep.Extracting;

    /// <param name="reduceNow">Collectables gathered to be reduced; reduced between nodes as soon as they're in the bags.</param>
    /// <param name="gatherAreas">
    /// Targets whose nodes the node data doesn't know (allied society quest nodes), by item: searched for in their area
    /// and recognised by their gathering point base. Orders pass none.
    /// </param>
    public void Begin(IEnumerable<GatherTarget> gatherTargets, Func<GatherTarget, int> leftOf, Func<IReadOnlySet<uint>> collectablesNeeded,
        Func<IReadOnlySet<uint>>? reduceNow = null, IReadOnlyDictionary<uint, GatherArea>? gatherAreas = null, GatherVisit? visit = null)
    {
        instanceTrip.Cancel();
        this.visit = visit;
        offered = null;
        extra = null;
        VisitEnded = UsedUp = SlotMissing = false;
        lastClick = default;
        targets = gatherTargets.Where(t => t.Supply != Supply.Fish).ToList();
        if (Services.Objects.LocalPlayer is { } player) TimedWindows.SetCharacter(Services.PlayerState.ContentId, player.CurrentWorld.RowId);
        ResetRareSwing();
        left = leftOf;
        neededCollectables = collectablesNeeded;
        this.reduceNow = reduceNow ?? (() => new HashSet<uint>());
        areas = gatherAreas?.ToDictionary(kv => kv.Key, kv => kv.Value) ?? new Dictionary<uint, GatherArea>();
        area = null;
        areaRounds = 0;
        plan = null;
        solving = null;
        luckUsed = collectableFull = false;
        lastIntegrity = 0;
        spotSearch.Clear();
        givenUp.Clear();
        resting = [];
        fullAt.Clear();
        giveUps.Clear();
        skipNodes.Clear();
        abandoned.Clear();
        drops.Clear();
        revival.Clear();
        reviving = false;
        unreachable.Clear();
        FailedItems = TryAgain = [];
        lastVisitEnd = null;
        visitStart = null;
        wasOnNode = false;
        interaction = new();
        leaving = null;
        NeedsReview = false;
        gpWaitSince = null;
        gpWaitedThisCycle = 0;
        Waiting = false;
        WaitingToRetry = false;
        Failure = null;
        Go(Step.Choose);
    }

    private void ResetRareSwing()
    {
        rareOpenedAt = null;
        lastRareSwing = false;
    }

    private void NodeClosed()
    {
        if (lastRareSwing && rareOpenedAt is { } opened && node is { OncePerWindow: true } rare)
        {
            TimedWindows.Harvested(rare.TerritoryId, rare.BaseId, rare.Mask, opened);
            UsedUp = true;
        }
        ResetRareSwing();
        wasOnNode = false;
        interaction = new();
        OnVisitEnd();
        plan = null;
        solving = null;
        luckUsed = false;
        collectableFull = false;
        if (node != null && current != null) MarkVisitedAt(lastNodePosition);
        if (node != null)
        {
            revival.Closed(node.BaseId, lastNodePoint, lastIntegrity);
            if (!reviving && current is { } own && GameState.GatheredInBags(own.ItemId) > itemsAtOpen) revival.Gained(own.ItemId, node.BaseId);
        }
        if (lastNodeObject != 0) skipNodes[lastNodeObject] = DateTime.UtcNow + JustGathered;
    }

    public void Pause()
    {
        CancelTour();
        instanceTrip.Cancel();
        // Nothing half-done stays behind (its windows, or the run's slot stop waiting on an extraction).
        upkeep.Cancel();
        if (step == Step.Idle) return;
        leaving = null;
        ObserveGatheringSlot?.Invoke(0);
        if (wasOnNode && !OnNode) NodeClosed();
        lastVisitEnd = null;
        EndGpWait();
        travel.Cancel();
        Navigator.Stop();
        step = Step.Paused;
        Status = L("Paused");
    }

    public void Resume()
    {
        // The time paused doesn't count against the wait for a busy game or for a change at the node.
        nodeBusySince = default;
        stall.Reset();
        if (step == Step.Paused) Go(Step.Choose);
    }

    public void Stop()
    {
        CancelTour();
        instanceTrip.Cancel();
        upkeep.Cancel();
        ObserveGatheringSlot?.Invoke(0);
        if (wasOnNode && !OnNode) NodeClosed();
        wasOnNode = false;
        interaction = new();
        leaving = null;
        visitStart = null;
        lastVisitEnd = null;
        EndGpWait();
        travel.Cancel();
        Navigator.Stop();
        step = Step.Idle;
        Status = "";
    }

    /// <summary>Stops gathering now. Only an interaction this worker sent can claim a window for closing.</summary>
    public GatheringDeparture StopAtNode(DateTimeOffset now, bool landWorker = true)
    {
        var onClosed = TimedWindows.HarvestOnClose(node, rareOpenedAt, landWorker && wasOnNode && lastRareSwing && OnNode);
        var departure = new GatheringDeparture(now, interaction, landWorker, onClosed);
        Stop();
        return departure;
    }

    public static LeaveGathering LeaveNode(GatheringDeparture departure, DateTimeOffset now, bool observeOnly = false)
    {
        var c = Services.Condition;
        var readable = Services.Framework.IsInFrameworkUpdateThread && Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded
            && Services.Objects.LocalPlayer is { IsDead: false } && !c[ConditionFlag.BetweenAreas] && !c[ConditionFlag.BetweenAreas51]
            && !c[ConditionFlag.LoggingOut];
        var safe = !observeOnly && readable && !c[ConditionFlag.ExecutingGatheringAction] && !Scene.Busy;
        var action = departure.Next(now, safe, readable && c[ConditionFlag.Gathering], readable && Interact.IsOpen("Gathering"),
            readable && Interact.IsOpen("GatheringMasterpiece"), readable ? Services.Targets.Target?.GameObjectId : null, readable);
        if (action == LeaveGathering.CloseCollectable) Interact.Close("GatheringMasterpiece");
        else if (action == LeaveGathering.CloseGathering) Interact.Close("Gathering");
        return action;
    }

    /// <summary>A node this worker clicked is open, or its window is on the way.</summary>
    public bool NodeClaimed => interaction.Active;

    private bool WatchesNode => ProtectManualNodes || visit != null || NodeClaimed;

    private NodeAccess ObserveAccess(bool open)
        => interaction.Observe(DateTimeOffset.UtcNow, open, open || interaction.PendingUntil.HasValue ? Services.Targets.Target?.GameObjectId : null);

    /// <summary>
    /// For the frames an owner doesn't tick this worker because the game is busy: a node's window that opens meanwhile is seen in time,
    /// and doesn't pass for one the player opened.
    /// </summary>
    public void ObserveNode()
    {
        if (step is Step.Idle or Step.Paused || GameState.AreaLoads.Loading || Services.Objects.LocalPlayer is not { IsDead: false }) return;
        if (WatchesNode) ObserveAccess(NodeWindowOpen);
    }

    public void Tick(bool finishOnly = false)
    {
        if (step is Step.Idle or Step.Paused) return;
        if (GameState.AreaLoads.Loading || Services.Objects.LocalPlayer is not { IsDead: false } me)
        {
            ObserveGatheringSlot?.Invoke(0);
            ResetRareSwing();
            return;
        }
        if (TimedWindows.SetCharacter(Services.PlayerState.ContentId, me.CurrentWorld.RowId))
        {
            ResetRareSwing();
            unreachable.Clear();
        }
        if (wasOnNode && !OnNode) ObserveGatheringSlot?.Invoke(0);

        if (leaving is var (way, why)) { LeaveStuckNode(way, why); return; }
        // A node closing takes a few busy frames as well: they don't count towards the next one.
        if (!NodeWindowOpen) nodeBusySince = default;
        if (WatchesNode)
        {
            // Observe even during an action delay so a closed window cannot lend its receipt to a replacement.
            var open = NodeWindowOpen;
            var access = ObserveAccess(open);
            var protect = ProtectManualNodes || visit != null;
            if (protect && access == NodeAccess.Foreign)
            {
                NeedsReview = true;
                Fail(GatheringDeparture.ManualClose);
                return;
            }
            if (protect && access == NodeAccess.Pending || access != NodeAccess.Foreign && open && !OnNode)
            {
                if (open && BusyTooLong()) LeaveAndFail(L("The game stayed busy at the node."));
                return;
            }
        }
        if (extra != null && !OnNode) { VisitEnded = true; return; }
        if (instanceTrip.Busy)
        {
            if (finishOnly) { instanceTrip.Cancel(); return; }
            instanceTrip.Tick();
            Status = instanceTrip.Status;
            if (instanceTrip.Failure is { } reason) Fail(reason);
            else if (!instanceTrip.Busy) Go(instanceTrip.Departed ? Step.Buffs : Step.Approach);
            return;
        }
        if (DateTime.UtcNow < waitUntil) return;
        LearnVisibleNodes();
        if (OnNode)
        {
            if (!wasOnNode) OnVisitStart();
            wasOnNode = true;
            WorkNode();
            return;
        }
        if (wasOnNode)
        {
            // The node closed: it respawns elsewhere in its group, so mark this spot and pick again.
            NodeClosed();
            Go(Step.Choose, 0.8);
            return;
        }

        if (finishOnly && step != Step.Upkeep) return;
        if (node is { Timed: true } timed && step is Step.Gear or Step.Buffs or Step.CompareSpots or Step.Travel or Step.Approach or Step.Interact)
        {
            if (!OnGatheringWorld(timed))
            {
                travel.Cancel();
                Navigator.Stop();
                Go(Step.Choose);
                return;
            }
            if (WindowClosed) { LeaveClosedWindow(); return; }
            if (step != Step.Gear && !TimedNodeGear.Ready(timed.ClassJobId, timed.TerritoryId))
            {
                if (step == Step.Travel && !travel.Moving && !travel.Done)
                {
                    PrepareTimedGear(timed); // keep the teleport or shard transfer in progress
                    return;
                }
                travel.Cancel();
                Navigator.Stop();
                Go(Step.Gear);
                return;
            }
            if (step != Step.Gear) timedGear.Reset();
        }
        if (visit?.OpensAt > GameState.ScheduleNow && step is Step.Approach or Step.Interact) return;
        // The detour's time is up on the way to another of the group's nodes: back to the item's own spots.
        if (reviving && step is Step.Travel or Step.Approach && !revival.Working(current!.Value.ItemId, node!.BaseId, DateTime.UtcNow))
        {
            travel.Cancel();
            Navigator.Stop();
            Go(Step.Choose);
            return;
        }
        switch (step)
        {
            case Step.Upkeep:
                upkeep.Tick();
                Status = upkeep.Status;
                if (!upkeep.Busy) Go(Step.Choose);
                return;
            case Step.Choose: Choose(); return;
            case Step.Gear: Gear(); return;
            case Step.Buffs: Buffs(); return;
            case Step.CompareSpots:
                // The mount flies on meanwhile (half a second at most, NodeTourAsk's own limit).
                if (flyingOn) travel.Tick();
                // Stopped meanwhile (the player steers, say): chosen again after a moment, as after any trip that fails.
                if (flyingOn && travel.Current == Travel.State.Failed) { Go(Step.Choose, 2); return; }
                if (nodeTimes?.Waiting(DateTime.UtcNow) == true) return;
                if (flyingOn) NextSpotInFlight();
                else NextSpot();
                return;
            case Step.Travel: TravelTick(me); return;
            case Step.Approach: ApproachTick(me); return;
            case Step.Interact: InteractTick(me); return;
        }
    }

    // ------------------------------------------------------------------ choosing a node

    /// <summary>What the last choice chose from: where the next item is gathered, known while the last node of this one is open.</summary>
    private List<(GatherTarget Target, GatherPoint Point, long Score)> lastCandidates = [];

    /// <summary>The zone the owner goes to once everything is gathered (a crafting place); null: none, or not known.</summary>
    public Func<uint?>? ZoneAfterwards { get; set; }

    private void LoadNextZone()
    {
        if (visit != null || current is not { } now || left(now) > NodeChoice.LastNodeLeft) return;
        var zone = NodeChoice.NextZone(lastCandidates, now.ItemId, Services.ClientState.TerritoryType, left)
            ?? (targets.Any(t => t.ItemId != now.ItemId && left(t) > 0) ? null : ZoneAfterwards?.Invoke());
        if (zone is { } next) Navigator.LoadAhead(next);
    }

    private void Choose()
    {
        onArrival.Clear();
        // A visit to one node (the Gathering Log) leaves materia and reduction alone, but its gear wears all the same.
        if (visit == null ? upkeep.Begin(neededCollectables, reduceNow()) : upkeep.BeginRepair()) { Go(Step.Upkeep); return; }
        var now = GameState.ScheduleNow;
        var here = Services.ClientState.TerritoryType;
        var unlocked = Teleporter.Unlocked();
        var reach = new Dictionary<uint, bool>();
        // A single visit sets off from here, now: a zone only its border leads into counts, as in the survey that chose it.
        bool CanReach(uint t) => reach.TryGetValue(t, out var r) ? r : reach[t] = Teleporter.CanReach(t, fromHere: visit != null);

        var candidates = new List<(GatherTarget Target, GatherPoint Point, long Score)>();
        var closed = new List<(uint Item, TimeSpan? Opens)>();
        var job = GameState.CurrentJob;
        var skipped = new Dictionary<uint, DateTime>();
        void Skip(uint item, DateTime until) => skipped[item] = skipped.TryGetValue(item, out var sooner) && sooner < until ? sooner : until;
        var homeWorldNeeded = false;
        // Nodes in view that can be opened, by their point: one right here beats a trip to another spawn spot.
        var me = Services.Objects.LocalPlayer?.Position ?? Vector3.Zero;
        var inView = Services.Objects
            .Where(o => o.ObjectKind == ObjectKind.GatheringPoint && o.IsTargetable
                        && !(skipNodes.TryGetValue(o.GameObjectId, out var until) && DateTime.UtcNow < until))
            .GroupBy(o => o.BaseId)
            .ToDictionary(g => g.Key, g => g.Min(o => Vector3.Distance(o.Position, me)));

        // A quest's own node, in its area: searched for there (the node data doesn't know it).
        foreach (var t in targets)
        {
            if (!areas.TryGetValue(t.ItemId, out var a) || left(t) <= 0) continue;
            if (abandoned.Contains(a.PointBase) || (a.Territory != here && !CanReach(a.Territory)))
            {
                if (unreachable.Add(t.ItemId))
                    log(abandoned.Contains(a.PointBase)
                        ? L($"Stopped trying to gather {Catalog.ItemName(t.ItemId)}: its node couldn't be found, landed at or opened.")
                        : L($"Can't get to where {Catalog.ItemName(t.ItemId)} is gathered."), true);
                continue;
            }
            if (givenUp.TryGetValue(a.PointBase, out var until) && DateTime.UtcNow < until) { Skip(t.ItemId, until); continue; }
            Waiting = false;
            WaitingToRetry = false;
            current = t;
            reviving = false;
            area = a;
            sharedPoints.Clear();
            nodePoints = a.PointId != 0 ? [a.PointId] : Catalog.Gather.PointsOfBase(a.PointBase).ToHashSet();
            node = new GatherPoint(nodePoints.FirstOrDefault(), a.PointBase, a.Territory, a.ClassJob, 0, false, 0, 0, 0, false);
            Go(Step.Gear);
            return;
        }

        foreach (var t in targets)
        {
            if (left(t) <= 0 || areas.ContainsKey(t.ItemId)) continue;
            if (CarriesNoMore(t.ItemId))
            {
                if (unreachable.Add(t.ItemId)) log(L($"You can't carry any more {Catalog.ItemName(t.ItemId)}."), true);
                continue;
            }
            var any = false;
            var dropped = false;
            var homeOnly = false;
            foreach (var p in Catalog.GatherPoints(t.ItemId))
            {
                if (visit is { } v && (p.BaseId != v.BaseId || p.TerritoryId != v.Territory)) continue;
                if (PlanService.JobLevel(p.ClassJobId) < p.Level) continue;
                if (p.Tome != 0 && !ItemUnlocks.IsLearned(p.Tome)) continue;
                var spots = BasePositions(t.ItemId, p);
                if (spots.Count == 0 || !CanReach(p.TerritoryId)) continue;
                if (!OnGatheringWorld(p)) { homeOnly = true; continue; }
                if (abandoned.Contains(p.BaseId) || drops.Blocks(t.ItemId, p.BaseId, p.TerritoryId == here && inView.ContainsKey(p.PointId))) { dropped = true; continue; }
                any = true;
                if (p.Timed && !WindowAvailable(p, now))
                {
                    closed.Add((t.ItemId, TimedWindows.Wait(p.TerritoryId, p.BaseId, p.Mask, now)));
                    continue;
                }
                if (givenUp.TryGetValue(p.BaseId, out var until) && DateTime.UtcNow < until) { Skip(t.ItemId, until); continue; }
                // Timed nodes first (short windows), then this zone, then the cheapest teleport; the job already on breaks a tie.
                var cost = p.TerritoryId == here ? 0 : unlocked.Where(d => d.TerritoryId == p.TerritoryId).Select(d => (int)d.GilCost).DefaultIfEmpty(5000).Min();
                var near = p.TerritoryId == here && inView.TryGetValue(p.PointId, out var seen) && seen < InView ? seen : (float?)null;
                var late = p.Timed && near == null && NodeChoice.ClosesFirst(Eorzea.UpFor(p.Mask, now), p.TerritoryId != here, TripYalms(p.TerritoryId, spots, unlocked));
                var score = NodeChoice.Score(p.Timed, cost, near, p.ClassJobId == job, late);
                candidates.Add((t, p, score));
            }
            homeWorldNeeded |= !any && homeOnly;
            // A drop lifted by its node coming into view: reachable again.
            if (any) unreachable.Remove(t.ItemId);
            if (!any && unreachable.Add(t.ItemId))
                log(homeOnly ? L($"Return to your Home World to gather {Catalog.ItemName(t.ItemId)} at its timed node.")
                    : dropped
                    ? L($"Stopped trying to gather {Catalog.ItemName(t.ItemId)}: its node couldn't be found, landed at or opened.")
                    : L($"No node you can reach and gather {Catalog.ItemName(t.ItemId)} at (level, folklore tome, zone, or no known position)."), true);
        }

        resting = skipped.Where(s => candidates.All(c => c.Target.ItemId != s.Key)).ToDictionary(s => s.Key, s => s.Value);

        // Every item still needed has no node the character can get to: nothing to wait for.
        var stillNeeded = targets.Where(t => left(t) > 0).ToList();
        if (stillNeeded.Count > 0 && stillNeeded.All(t => unreachable.Contains(t.ItemId)))
        {
            if (!homeWorldNeeded) FailedItems = stillNeeded.Select(t => t.ItemId).ToArray();
            TryAgain = FailedItems.Intersect(drops.Items).ToArray();
            Fail(homeWorldNeeded ? L("Return to your Home World to gather at timed nodes, then resume the order.")
                : stillNeeded.All(t => CarriesNoMore(t.ItemId)) ? L($"You can't carry any more {string.Join(", ", stillNeeded.Select(t => Catalog.ItemName(t.ItemId)))}.")
                : L($"Can't gather {string.Join(", ", stillNeeded.Select(t => Catalog.ItemName(t.ItemId)))}: no node you can reach (level, folklore tome, zone, no known position, or a node that couldn't be found, landed at or opened). Get them yourself."));
            return;
        }
        lastCandidates = candidates;
        if (NodeChoice.Pick(candidates) is not { } pick)
        {
            // Not with a timed node about to open: that one comes first.
            var soon = TimeSpan.FromMinutes(core.Config.Run.TimedLeadMinutes) + WindowHandBack.Margin;
            if (LeaveRatherThanRetry && skipped.Count > 0 && !closed.Any(c => c.Opens <= soon))
            {
                FailedItems = stillNeeded.Select(t => t.ItemId).Where(id => skipped.ContainsKey(id) || unreachable.Contains(id)).ToArray();
                TryAgain = FailedItems.Where(id => skipped.ContainsKey(id) || drops.Items.Contains(id)).ToArray();
                Fail(lastGiveUp);
                return;
            }
            Waiting = true;
            WaitingToRetry = skipped.Count > 0;
            lastVisitEnd = null;
            Status = TimedNodeWindows.WaitingText(closed, Catalog.ItemName, gaveUp: skipped.Count > 0);
            Wait(3);
            return;
        }
        Waiting = false;
        WaitingToRetry = false;
        current = pick.Target;
        area = null;
        node = pick.Point;
        sharedPoints = pick.Shared;
        nodePoints = Catalog.GatherPoints(pick.Target.ItemId).Where(pick.Point.SameSite).Select(p => p.PointId).ToHashSet();
        // Its own node seen again ends the detour: the way to the others is only worth it while it is gone.
        reviving = revival.Working(pick.Target.ItemId, pick.Point.BaseId, DateTime.UtcNow)
            && !(pick.Point.TerritoryId == here && nodePoints.Any(inView.ContainsKey));
        if (reviving) nodePoints = OtherPoints(pick.Point, nodePoints).Where(p => !revival.WasOpened(p)).ToHashSet();
        Go(Step.Gear);
    }

    /// <summary>The straight line, height left out, to the nearest of the spots: from here in this zone, else from the zone's nearest aetheryte; 0 when neither is known.</summary>
    private static float TripYalms(uint zone, List<GatheringSpot> spots, List<Teleporter.Destination> unlocked)
    {
        var from = zone == Services.ClientState.TerritoryType
            ? Services.Objects.LocalPlayer is { } me ? [me.Position] : Array.Empty<Vector3>()
            : unlocked.Where(d => d.TerritoryId == zone && d.Estate == null).Select(d => Teleporter.Position(d.AetheryteId)).OfType<Vector3>().ToArray();
        return from.Length == 0 ? 0 : spots.Min(s => from.Min(p => Across(p, s.At)));
    }

    /// <summary>The group's points in this zone that don't give the item.</summary>
    private IEnumerable<uint> OtherPoints(GatherPoint site, HashSet<uint> own)
    {
        var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.GatheringPoint>();
        return Catalog.Gather.PointsOfBase(site.BaseId).Where(p => !own.Contains(p) && sheet.GetRowOrDefault(p)?.TerritoryType.RowId == site.TerritoryId);
    }

    /// <summary>The spots to look at for the node chosen: the item's own, or those of the group's other points while they are gathered to bring it back.</summary>
    private List<GatheringSpot> SearchSpots(uint itemId, GatherPoint site) => reviving ? SpotsOf(nodePoints) : BasePositions(itemId, site);

    private List<GatheringSpot> SpotsOf(IEnumerable<uint> gatheringPoints)
        => gatheringPoints.SelectMany(p => Catalog.Gather.Positions(p).Select(pos => new GatheringSpot(p, pos))).ToList();

    /// <summary>
    /// Known spawn spots of a node (every GatheringPoint of the base), each with where to stand. For a quest node in an
    /// area of its own: where its points were seen before (learned on this PC), then places to look from: the centre,
    /// and around it when the area is wide (point 0).
    /// </summary>
    private List<GatheringSpot> BasePositions(uint itemId, GatherPoint site)
    {
        if (area is { } a && a.PointBase == site.BaseId && a.Territory == site.TerritoryId) return AreaSpots(a);
        return SpotsOf(Catalog.GatherPoints(itemId).Where(site.SameSite).Select(p => p.PointId));
    }

    /// <summary>A wider area than this is looked over from points around its centre too.</summary>
    private const float WideArea = 30f;

    private List<GatheringSpot> AreaSpots(GatherArea a)
    {
        var spots = new List<GatheringSpot>();
        // Seen before: points of the base are only ever in the society's zone, but keep to the area's surroundings.
        var reach = a.Radius > 0 ? a.Radius + InView : float.MaxValue;
        foreach (var point in nodePoints)
        foreach (var pos in Catalog.Gather.Positions(point))
            if (Across(pos, a.Centre) <= reach) spots.Add(new(point, pos));
        if (a.PointId != 0) return spots.Count > 0 ? spots : [new(a.PointId, a.Centre)];
        spots.Add(new(0, a.Centre, a.PointBase));
        if (a.Radius > WideArea)
            for (var k = 0; k < 4; k++)
            {
                var angle = k * MathF.PI / 2;
                spots.Add(new(0, a.Centre + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * (a.Radius * 0.6f), a.PointBase));
            }
        return spots;
    }

    // ------------------------------------------------------------------ getting ready

    private void Gear()
    {
        var job = node!.ClassJobId;
        if (node.Timed)
        {
            if (PrepareTimedGear(node)) Go(Step.Buffs);
            return;
        }
        Status = L($"Changing to {ClassJobs.Abbreviation(job)}");
        if (GameState.CurrentJob == job) { Go(Step.Buffs); return; }
        // The game changes no class in combat. A gatherer can't fight back, so a fight is waited out only briefly (the run
        // stops and the player deals with it); the change itself then gets its own ten seconds. A hard cap bounds the lot.
        var inCombat = Services.Condition[ConditionFlag.InCombat];
        var waited = DateTime.UtcNow - stepSince;
        if (inCombat && waited > GearChangeCombatLimit) { Fail(L($"Couldn't change to {ClassJobs.Abbreviation(job)}: still in combat.")); return; }
        if (!inCombat && waited > GearChangeLimit + gearCombatTime || waited > GearChangeHardLimit) { Fail(L($"Couldn't change to {ClassJobs.Abbreviation(job)}.")); return; }
        var set = GameState.BestGearset(job);
        if (set < 0) { Fail(L($"No gearset saved for {ClassJobs.Abbreviation(job)}.")); return; }
        if (inCombat) gearCombatTime = waited;
        else GameState.EquipGearset(set);
        Wait(1.5);
    }

    private static readonly TimeSpan GearChangeLimit = TimeSpan.FromSeconds(10), GearChangeCombatLimit = TimeSpan.FromSeconds(30),
        GearChangeHardLimit = TimeSpan.FromSeconds(60);
    /// <summary>How far into the class change the last fight lasted: the change gets its own ten seconds after it.</summary>
    private TimeSpan gearCombatTime;

    private bool PrepareTimedGear(GatherPoint point)
    {
        var ready = timedGear.Tick(point.ClassJobId, point.TerritoryId, out var status, out var failure);
        Status = status;
        if (failure != null) Fail(failure);
        else if (!ready) Wait(0.25);
        return ready;
    }

    /// <summary>Prospect/Triangulate (shows nodes on the minimap), Stealth, and Truth for timed nodes; on foot only.</summary>
    private void Buffs()
    {
        var job = node!.ClassJobId;
        if (!Services.Condition[ConditionFlag.Mounted] && !Services.Condition[ConditionFlag.InCombat])
        {
            // TimedNodeGear already handles Sneak on arrival in the node's territory.
            foreach (var (action, status) in new[] { GatherActions.Prospect(job), node.Timed ? GatherActions.Truth(job) : GatherActions.Sneak(job) })
            {
                if (GatherActions.HasStatus(status)) continue;
                if (GatherActions.Use(action)) { Wait(1.2); return; }
            }
        }
        NextSpot();
    }

    /// <summary>The chosen node is timed and its window has closed: it won't be at any of its spots until the next one.</summary>
    private bool WindowClosed => node is { Timed: true } n && !WindowAvailable(n, GameState.ScheduleNow);

    public static bool OnGatheringWorld(GatherPoint site)
    {
        var me = Services.Objects.LocalPlayer;
        return site.CanVisit(me?.HomeWorld.RowId ?? 0, me?.CurrentWorld.RowId ?? 0);
    }

    private bool WindowAvailable(GatherPoint p, DateTimeOffset now)
        => visit?.OpensAt > now || TimedWindows.Wait(p.TerritoryId, p.BaseId, p.Mask, now) == TimeSpan.Zero;

    /// <summary>
    /// Leaves a timed node whose window closed on the way or between its spots, and chooses again: what's up now
    /// (regular nodes, another timed one), or waiting for the next window when nothing is.
    /// </summary>
    private void LeaveClosedWindow()
    {
        travel.Cancel();
        Navigator.Stop();
        log(L($"The {Catalog.ItemName(current!.Value.ItemId)} node's time is over; on to what can be gathered now."), false);
        Go(Step.Choose);
    }

    /// <summary>
    /// <see cref="NextSpot"/> with the trip to the spot before still under way: a mount in the air takes the new goal as it flies
    /// (<see cref="TripRedirect.WhyNotNextSpot"/>) instead of standing there until the way is worked out. Where the run does something else
    /// first, or the trip can't take it, the trip is stopped as ever.
    /// </summary>
    private void NextSpotInFlight()
    {
        flyingOn = true;
        NextSpot();
        if (step == Step.CompareSpots) return;
        if (step != Step.Travel) StopTrip();
    }

    private void StopTrip()
    {
        travel.Cancel();
        Navigator.Stop();
    }

    /// <summary>Hands the trip under way its next spot; false, with nothing changed, when it needs a trip of its own.</summary>
    private bool FlyOnTo(string what, Vector3 me, Vector3 stand, float range, bool beside)
    {
        var here = Services.ClientState.TerritoryType;
        var (walking, manoeuvre, transport, moving) = travel.RedirectState;
        var why = TripRedirect.WhyNotNextSpot(new RedirectCheck(here, here, node!.TerritoryId, OrdinaryLeg: !travel.Done, PortalAhead: false, Giver: false,
                ModeChanged: false, walking, manoeuvre, transport, moving),
            Services.Condition[ConditionFlag.InFlight], Across(me, stand), beside == endsBeside);
        if (why == null && !travel.Redirect(what, new Vector2(stand.X, stand.Z), range, VisibleStand, spot.ApproachHeight(stand)))
            why = "a saved landing for the next spot";
        DebugLog.Write("gather", why == null ? "flying on to the next spot" : $"not flying on to the next spot ({why}); starting again");
        return why == null;
    }

    /// <summary>Travels to a visible node, else a recorded spawn, then the quest's suggested search area.</summary>
    private void NextSpot()
    {
        if (WindowClosed) { LeaveClosedWindow(); return; }
        if (node is { Timed: true } timed && !TimedNodeGear.Ready(timed.ClassJobId, timed.TerritoryId)) { Go(Step.Gear); return; }
        var me = Services.Objects.LocalPlayer!.Position;
        // A node of this group already in view (the one next to the node just gathered): straight there.
        var inZone = Services.ClientState.TerritoryType == node!.TerritoryId;
        var sent = spot;
        var seen = inZone ? LiveNode() : null;
        if (seen == null && inZone && ConfirmEmptySite && skipNodes.Count > 0 && LiveNode(includeSkipped: true) != null)
        {
            WaitForSkippedNode();
            return;
        }
        if (seen != null && (ConfirmEmptySite || Vector3.Distance(seen.Position, me) < InView))
        {
            spot = new(seen.BaseId, seen.Position);
            liveDestination = (seen.GameObjectId, spot);
        }
        else
        {
            liveDestination = null;
            var spots = SearchSpots(current!.Value.ItemId, node);
            var from = inZone ? me : visit?.Position;
            var now = GameState.ScheduleNow;
            var open = ConfirmEmptySite ? TimedWindows.Remaining(node, spots, from, now) : spotSearch.Remaining(spots, from);
            if (open.Count == 0)
            {
                if (reviving)
                {
                    // Every other spot of the group was looked at: back to the item's own.
                    revival.End();
                    Go(Step.Choose);
                    return;
                }
                if (area != null && ++areaRounds >= AreaRounds)
                {
                    Fail(L($"Couldn't find the node for {Catalog.ItemName(current.Value.ItemId)} around the quest's gathering area; gather it yourself."));
                    return;
                }
                if (ConfirmEmptySite)
                {
                    if (spots.Count == 0 || node.Mask == Eorzea.AllHours)
                    {
                        GiveUpGroup(L($"Couldn't confirm the spawn spots and next opening for {Catalog.ItemName(current.Value.ItemId)}."));
                        return;
                    }
                    var sweep = TimedWindows.FinishSweep(node, now);
                    if (sweep.Closed && visit != null)
                    {
                        // A pinned visit ends here. Its owner counts retries across visits and can try another group.
                        FailedItems = TryAgain = [current.Value.ItemId];
                        Fail(sweep.Failure ?? L($"Could not find an available node for {Catalog.ItemName(current.Value.ItemId)}."));
                        return;
                    }
                    if (sweep.Failure is { } why) { GiveUpGroup(why, nextOpening: true); return; }
                    if (sweep.Closed)
                        log(L($"No node found at the {Catalog.ItemName(current.Value.ItemId)} spawn spots this window. Trying again at its next opening."), false);
                    Go(Step.Choose);
                    return;
                }
                if (area != null) spotSearch.Restart(spots);
                // Every known spot looked at, no node at any: a bounded number of rounds, then the run moves on.
                else if (spotSearch.StartAnotherRound(current.Value.ItemId, node.BaseId, spots) is var round and not SpotRound.Again)
                {
                    EmptySpots(round, spots.Count);
                    return;
                }
                open = spotSearch.Remaining(spots, from);
            }
            open = NodeChoice.PreferShared(open, sharedPoints);
            // Only compare recorded stands within the current zone. Quest searches and timed sweeps
            // keep their own order, and a visible node still interrupts the comparison above.
            var first = 0;
            if (inZone && area == null && !ConfirmEmptySite && open.Count is >= 2 and <= NodeTour.ExactLimit)
            {
                var stands = open.Select(s => Catalog.Gather.StandFor(s.Point, s.At)).ToArray();
                var handoff = open.Any(s => AntEggLedge.IsNode(s.Point, s.At)) ? AntEggLedge.HandoffRange : 2.8f;
                if (flyingOn) comparedFrom ??= me;
                if (!Navigator.TryNodeOrder(ref nodeTimes, comparedFrom ?? me, stands, handoff, out var order))
                {
                    if (step != Step.CompareSpots) Go(Step.CompareSpots);
                    return;
                }
                if (order != null) first = order[0];
            }
            spot = open[first];
        }
        var stand = Catalog.Gather.StandFor(spot.Point, spot.At);
        var range = AntEggLedge.IsNode(spot.Point, spot.At) ? AntEggLedge.HandoffRange : 2.8f;
        // An ordinary node (stood beside, not at a recorded stand) is left from a varied spot on the side the trip comes from.
        air = null;
        timedLanding = null;
        var item = Catalog.ItemName(current!.Value.ItemId);
        if (onArrival.FromArrival)
            DebugLog.Write("gather", $"spot chosen again on arrival in zone {node.TerritoryId}: "
                + (sent.Key == spot.Key ? $"the same one, {Across(me, spot.At):0} yalms away"
                    : $"point {spot.Point}, {Across(me, spot.At):0} yalms away, instead of point {sent.Point}, {Across(me, sent.At):0} yalms away"));
        var what = reviving ? L($"a node near the {item} node") : L($"the {item} node");
        var beside = stand == spot.At;
        if (!flyingOn || !FlyOnTo(what, me, stand, range, beside))
        {
            if (flyingOn) StopTrip();
            travel.GoTo(what, node.TerritoryId, new Vector2(stand.X, stand.Z), range,
                VisibleStand, spot.ApproachHeight(stand), variedEnd: beside, fromArrival: onArrival.FromArrival);
            endsBeside = beside;
        }
        onArrival.TripBegan(!inZone, ownOrder: ConfirmEmptySite || area != null || AntEggLedge.IsNode(spot.Point, spot.At));
        Go(Step.Travel);
    }

    private Vector3? VisibleStand()
    {
        var me = Services.Objects.LocalPlayer?.Position ?? Vector3.Zero;
        var c = Services.Condition;
        var speed = c[ConditionFlag.InFlight] || c[ConditionFlag.Diving] ? TripTimeModel.StartingFlySpeed
            : c[ConditionFlag.Mounted] ? TripTimeModel.StartingRideSpeed : TripTimeModel.StartingRunSpeed;
        var open = OpenNodes().ToList();
        var id = NodeChoice.HeadFor(liveDestination?.Id, open.Select(o => (o.GameObjectId, Vector3.Distance(o.Position, me))).ToList(), speed);
        var live = open.Find(o => o.GameObjectId == id);
        liveDestination = live == null ? null : (live.GameObjectId, new GatheringSpot(live.BaseId, live.Position));
        return live == null ? null : Catalog.Gather.StandFor(live.BaseId, live.Position);
    }

    /// <summary>A node of the group in view this far away is gone to directly.</summary>
    private const float InView = 100f;

    /// <summary>The nearest of <see cref="OpenNodes"/>.</summary>
    private IGameObject? LiveNode(bool includeSkipped = false)
    {
        var me = Services.Objects.LocalPlayer?.Position ?? Vector3.Zero;
        return OpenNodes(includeSkipped).OrderBy(o => Vector3.DistanceSquared(o.Position, me)).FirstOrDefault();
    }

    /// <summary>The nodes of the chosen group in view that can be opened: not the one just gathered, nor one that wouldn't open.</summary>
    private IEnumerable<IGameObject> OpenNodes(bool includeSkipped = false)
    {
        var now = DateTime.UtcNow;
        return Services.Objects
            .Where(o => o.ObjectKind == ObjectKind.GatheringPoint && o.IsTargetable && nodePoints.Contains(o.BaseId)
                        && (!ConfirmEmptySite || !TimedWindows.FailedLiveSpot(node!, new(o.BaseId, o.Position), GameState.ScheduleNow))
                        && (includeSkipped || !skipNodes.TryGetValue(o.GameObjectId, out var until) || now >= until));
    }

    private bool ConfirmEmptySite => node is { OncePerWindow: true };

    private void TravelTick(IGameObject me)
    {
        var inZone = Services.ClientState.TerritoryType == node!.TerritoryId;
        // Before travel's own tick, which weighs the aethernet and a teleport within the zone for the spot it was sent to.
        if (onArrival.Due(inZone, travel.BeforeFirstStep)) { NextSpot(); return; }
        travel.Tick();
        if (inZone && travel.Current == Travel.State.Walking) onArrival.SetOff();
        Status = travel.Status;
        if (travel.Current == Travel.State.Failed)
        {
            if (travel.TicketFailure is { } ticket) { Fail(ticket); return; }
            var item = Catalog.ItemName(current!.Value.ItemId);
            var why = reviving ? L($"Couldn't get to a node near the {item} node: {travel.Failure}") : L($"Couldn't get to the {item} node: {travel.Failure}");
            var tried = liveDestination?.Spot ?? spot;
            if (ConfirmEmptySite) { FailedTimedSpot(tried, why); return; }
            log(why, true);
            if (liveDestination is { } failed)
                skipNodes[failed.Id] = DateTime.UtcNow + GiveUpFor;
            MarkTravelledSpot(arrived: false);
            // Only a way that fails for the spot itself counts (not a busy teleport or a crowded server); quest areas keep their own bound.
            if (travel.SpotOutOfReach && !travel.PassingRefusal && area == null && !reviving && spotSearch.TripFailed(current!.Value.ItemId, node!.BaseId, tried))
            {
                DropUnreachableGroup();
                return;
            }
            Go(Step.Choose, 2);
            return;
        }
        if (travel.Current != Travel.State.Arrived)
        {
            CheckFromAir(me);
            return;
        }
        spotSearch.TripArrived();
        var schedule = GameState.ScheduleNow;
        if (visit?.OpensAt is { } opens && opens > schedule)
        {
            var local = ScheduleClock.Translate(opens, schedule, DateTimeOffset.UtcNow);
            Status = TimedNodeWindows.IsRecheck(node.Mask, opens, schedule) ? L("Waiting to check the node again")
                : L($"Waiting for {Catalog.ItemName(current!.Value.ItemId)}. The node opens at {local?.LocalDateTime:g} local time.");
            Wait(0.5);
            return;
        }
        var live = LiveNode();
        if (visit != null && node.Timed)
        {
            var now = DateTime.UtcNow;
            timedLanding ??= new TimedLanding(spot.At, now);
            var ready = ObjectsReady(node.TerritoryId) && (live != null ||
                GatherActions.HasStatus(GatherActions.Prospect(node.ClassJobId).Status) &&
                (!node.OncePerWindow || GatherActions.HasStatus(GatherActions.Truth(node.ClassJobId).Status)));
            var age = AirCheck.WindowAge(node.Mask, schedule);
            switch (timedLanding.Observe(now, GameState.AreaLoads.Sequence, me.Position, ready, live != null, age))
            {
                case SpotArrival.WaitForNode:
                    Status = L("Waiting to check the node again");
                    Wait(0.25);
                    return;
                case SpotArrival.Unreachable:
                    TimedWindows.RetryUnconfirmed(node.TerritoryId, node.BaseId, node.Mask, schedule);
                    FailedItems = TryAgain = [current!.Value.ItemId];
                    Fail(L("Couldn't check the timed node. Check your gathering actions and try again."));
                    return;
            }
        }
        LogRangeSample(me, live);
        if (ConfirmEmptySite)
        {
            // A just-closed object may still be despawning or may still have swings after an interruption.
            live ??= LiveNode(includeSkipped: true);
            var stand = Catalog.Gather.StandFor(spot.Point, spot.At);
            var reached = Services.ClientState.TerritoryType == node!.TerritoryId && Vector3.Distance(me.Position, stand) <= NodeHere;
            if (!Eorzea.IsUp(node.Mask, schedule)) { LeaveClosedWindow(); return; }
            var skippedUntil = live != null && skipNodes.TryGetValue(live.GameObjectId, out var until) ? until : (DateTime?)null;
            switch (TimedWindows.Arrival(node, spot, schedule, reached, live == null ? null : Across(live.Position, me.Position),
                ScheduleClock.Translate(skippedUntil, DateTimeOffset.UtcNow, schedule)))
            {
                case SpotArrival.WaitForNode:
                    WaitForSkippedNode();
                    return;
                case SpotArrival.Unreachable:
                    if (live != null && liveDestination?.Id != live.GameObjectId) { NextSpot(); return; }
                    FailedTimedSpot(liveDestination?.Spot ?? spot, L($"Couldn't reach the {Catalog.ItemName(current!.Value.ItemId)} spawn spot."));
                    return;
                case SpotArrival.Empty:
                    DebugLog.Write("gather", $"landed check: no node of group {node.BaseId} at the spot, calling it empty (timed)");
                    RecordEmpty(EmptyHow.Landed);
                    NextSpot();
                    return;
            }
        }
        else if (live == null || Across(live.Position, me.Position) >= NodeHere)
        {
            DebugLog.Write("gather", $"landed check: no node of group {node!.BaseId} at the spot, calling it empty");
            RecordEmpty(EmptyHow.Landed);
            MarkTravelledSpot();
            NextSpot();
            return;
        }

        interactTries = 0;
        openingSince = null;
        approachWalks = 0;
        landing = default;
        mustLand = landingForCordial = noCordialThisVisit = false;
        if (live != null && node is { Timed: false } && area == null && visit == null && instanceTrip.Offer(live.Position))
        {
            Status = instanceTrip.Status;
            return;
        }
        Go(Step.Approach);
    }

    private static bool ObjectsReady(uint territory)
    {
        var c = Services.Condition;
        return Services.ClientState.TerritoryType == territory && !GameState.AreaLoads.Loading
            && !c[ConditionFlag.BetweenAreas] && !c[ConditionFlag.BetweenAreas51]
            && !c[ConditionFlag.OccupiedInCutSceneEvent] && !c[ConditionFlag.WatchingCutscene] && !c[ConditionFlag.WatchingCutscene78];
    }

    /// <summary>
    /// While a trip to a spot is under way, calls the spot empty from the object table once the character is near it and no node
    /// of the group shows (see <see cref="AirCheck"/>), so the run skips it without landing. Every doubt (loading, cutscene,
    /// another zone, the table not settled, a timed window not past its spawn grace, a node in the table at all) leaves the trip alone.
    /// </summary>
    private void CheckFromAir(IGameObject me)
    {
        if (!core.Config.Run.CheckNodesFromTheAir || node == null || area != null || visit != null || liveDestination != null) return;
        var now = DateTime.UtcNow;
        var usable = ObjectsReady(node.TerritoryId);
        // Frames the worker skipped (a loading screen, a pause) mean the table was not watched: start the settling over.
        if (!usable || airLoads != GameState.AreaLoads.Sequence || now - airLastLook > TimeSpan.FromSeconds(1)) airSettledSince = null;
        airLoads = GameState.AreaLoads.Sequence;
        airLastLook = now;
        if (!usable) return;
        airSettledSince ??= now;
        air ??= new AirCheck([spot.At]);
        if (!air.InRange(me.Position)) return;
        var seen = false;
        foreach (var o in Services.Objects)
            if (o.ObjectKind == ObjectKind.GatheringPoint && nodePoints.Contains(o.BaseId)) { seen = true; break; }
        var age = node.Timed ? AirCheck.WindowAge(node.Mask, GameState.ScheduleNow) : null;
        if (air.Observe(me.Position, seen, now - airSettledSince, age) != AirVerdict.Empty) return;
        DebugLog.Write("gather", $"air check: no node of group {node.BaseId} in the object table, {Across(me.Position, spot.At):0} yalms from its spot "
            + $"(item {current!.Value.ItemId}, timed {node.Timed}, window open {age?.TotalSeconds:0} s); calling the spot empty without landing");
        RecordEmpty(EmptyHow.Air);
        if (ConfirmEmptySite)
        {
            TimedWindows.ObserveEmpty(node, spot, GameState.ScheduleNow, true, false);
            spotSearch.TripArrived();
        }
        else MarkTravelledSpot();
        NextSpotInFlight();
    }

    /// <summary>Keeps what the game showed when a spot was called empty, for the bug report.</summary>
    private void RecordEmpty(EmptyHow how)
    {
        if (reviving) return; // not one of the item's spots
        EmptySpotEvidence.Record(how, node!, current!.Value.ItemId, spot.At, BasePositions(current.Value.ItemId, node!).Select(s => s.At).ToList());
    }

    /// <summary>Debug line for tuning <see cref="AirCheck.Range"/>: how near the nearest gathering object was when the trip landed.</summary>
    private void LogRangeSample(IGameObject me, IGameObject? live)
    {
        if (!rangeSamples.Allow(DateTime.UtcNow)) return;
        var nearest = Services.Objects.Where(o => o.ObjectKind == ObjectKind.GatheringPoint)
            .Select(o => (float?)Across(o.Position, me.Position)).Min();
        DebugLog.Write("gather", $"air range: landed {(live != null && Across(live.Position, me.Position) < NodeHere ? "with" : "without")} a node of group {node!.BaseId} here; "
            + $"nearest gathering object {(nearest is { } d ? $"{d:0.0} yalms" : "none in the table")}, air check range {AirCheck.Range:0}");
    }

    private void WaitForSkippedNode()
    {
        Status = L("Waiting to check the node again");
        Go(Step.Buffs, 0.5);
    }

    private void FailedTimedSpot(GatheringSpot failed, string why)
    {
        var now = GameState.ScheduleNow;
        if (WindowClosed) { LeaveClosedWindow(); return; }
        TimedWindows.FailedApproach(node!, failed, now, why);
        NextSpot();
    }

    /// <param name="arrived">False: the trip there failed (the spot counts as looked at, not as empty).</param>
    private void MarkTravelledSpot(bool arrived = true)
    {
        if (liveDestination is { } observed) MarkVisitedAt(observed.Spot.At, arrived);
        else spotSearch.Mark(spot, arrived);
        if (arrived) spotSearch.TripArrived();
    }

    /// <summary>
    /// Trips in a row to the group's points all failed (<see cref="GatheringSpotSearch.TripFailed"/>): the way there fails,
    /// so the group is dropped for the run at once rather than after rounds over every spot and the 10-minute give-ups.
    /// </summary>
    private void DropUnreachableGroup()
    {
        var trips = GatheringSpotSearch.FailedTripsBeforeGivingUp;
        DebugLog.Write("gather", $"{trips} trips in a row to group {node!.BaseId} for item {current!.Value.ItemId} in zone {node.TerritoryId} failed; dropping the group for the run");
        GiveUpGroup(L($"Couldn't get to the {Catalog.ItemName(current.Value.ItemId)} node {trips} times in a row."), forRun: true);
    }

    /// <summary>
    /// The rounds over the known spots ended without a node. Spots reached and empty: a regular node moves to another of its
    /// group's points when gathered, so waiting for it is no use: the others are gathered to bring it back (<see cref="NodeRevival"/>), else the item is dropped (<see cref="GatheringDrops"/>: until
    /// its own node shows up in view; a timed one is tried again later, as its windows change).
    /// No trip got to a spot: given up for a while, as when the way fails.
    /// </summary>
    private void EmptySpots(SpotRound why, int count)
    {
        var item = Catalog.ItemName(current!.Value.ItemId);
        var forRun = why == SpotRound.NoNodeFound && !node!.Timed;
        if (forRun && visit == null && area == null)
        {
            var others = SpotsOf(OtherPoints(node!, nodePoints));
            if (revival.Begin(current.Value.ItemId, node!.BaseId, others, DateTime.UtcNow))
            {
                spotSearch.Restart(others);
                DebugLog.Write("gather", $"the node of group {node.BaseId} for item {current.Value.ItemId} is used up in zone {node.TerritoryId}: "
                    + $"gathering the group's other points ({others.Count} known spots) to bring it back");
                log(L($"The {item} node is used up. Gathering others near it so that it comes back."), false);
                Go(Step.Choose);
                return;
            }
        }
        DebugLog.Write("gather", $"no node of group {node!.BaseId} for item {current.Value.ItemId} at its {count} known spot(s) in zone {node.TerritoryId} "
            + $"after {GatheringSpotSearch.RoundsWithoutNode} rounds ({why}); {(forRun ? "dropping it until its own node shows up" : "giving it up for now")}");
        var reason = why == SpotRound.NoneReached
            ? count == 1 ? L($"Couldn't get to the {item} node's one known spawn spot.") : L($"Couldn't get to any of the {item} node's {count} known spawn spots.")
            : count == 1 ? L($"No {item} node at its one known spawn spot.") : L($"No {item} node at any of its {count} known spawn spots.");
        if (!forRun) { GiveUpGroup(reason); return; }
        // Only this item: the group's other items come from its other points, where its node may well be up. Gathering one of
        // them may move the node, but won't restart the search unless this item's own point comes into view.
        drops.Drop(current.Value.ItemId, node.BaseId);
        log(L($"{reason} Not trying it again unless its node shows up."), true);
        Go(Step.Choose, 1);
    }

    /// <summary>
    /// The game opens a node from under 3.5 yalms across and under 3 up or down (a node set in a
    /// cliff, flown to from above, is often further); a little margin keeps clear of the edge. Not under water: a dive to a
    /// node on the bed is over up to 3 yalms above it, and there is no ground to land on for the rest.
    /// </summary>
    private static bool InReach(Vector3 node, Vector3 me)
        => Vector2.Distance(new Vector2(node.X, node.Z), new Vector2(me.X, me.Z)) < 3.2f
            && MathF.Abs(node.Y - me.Y) < (Services.Condition[ConditionFlag.Diving] ? 3f : 2.7f);

    private static bool CanOpenHere(IGameObject node, Vector3 feet)
    {
        if (InReach(node.Position, feet)) return true;
        if (!AntEggLedge.IsNode(node.BaseId, node.Position)) return false;
        var c = Services.Condition;
        return AntEggLedge.CanOpen(node.BaseId, node.Position, feet,
            !c[ConditionFlag.InFlight] && !c[ConditionFlag.Diving] && !c[ConditionFlag.Jumping] && !c[ConditionFlag.Jumping61],
            () => Interact.InReach(node), ClearSight);
    }

    private static bool ClearSight(Vector3 from, Vector3 to)
    {
        var ray = to - from;
        return !BGCollisionModule.RaycastMaterialFilter(from, Vector3.Normalize(ray), out _, ray.Length());
    }

    /// <summary>
    /// The last yalms. In reach: open it (from the mount too; opening lands and dismounts by itself).
    /// Otherwise land, then walk up to the node until the game lets it open.
    /// </summary>
    private void ApproachTick(IGameObject me)
    {
        if (landing.WaitForRoute(Navigator.Busy)) return;
        var live = LiveNode();
        if (live == null || Across(live.Position, me.Position) > NodeHere) { Navigator.Stop(); Go(Step.Choose); return; }
        var c = Services.Condition;
        var mounted = c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted];
        if (!mounted) mustLand = landingForCordial = false;
        // Landing only for a cordial, and the GP came back meanwhile: open from where we are.
        if (landingForCordial && NeedsGpFirst() == null) mustLand = landingForCordial = false;
        if (!mustLand && CanOpenHere(live, me.Position))
        {
            Navigator.Stop();
            Go(Step.Interact);
            return;
        }
        if (mounted)
        {
            Land(me, live);
            return;
        }
        if (Navigator.Busy) return;
        // Provenance's own navigation couldn't make the last walk: said once, and opened from here (no new walk).
        if (approachWalks > 0 && approachWalks < ApproachWalks && Navigator.Failure is { Retryable: false } navWhy)
        {
            log(L($"Walking up to the node: {navWhy.Text}"), false);
            approachWalks = ApproachWalks;
        }
        Navigator.Stop();
        if (approachWalks >= ApproachWalks)
        {
            // As close as the ground gets: try opening it from here.
            Go(Step.Interact);
            return;
        }
        approachWalks++;
        Status = L("Walking up to the node");
        // A node set in a wall or on a ledge can open from its recorded stand alongside it.
        var stand = Catalog.Gather.StandFor(live.BaseId, live.Position);
        var bank = AntEggLedge.IsNode(live.BaseId, live.Position);
        var goal = bank ? stand : Navigator.NearestPoint(stand, 3f, 4f) ?? stand;
        var range = bank ? AntEggLedge.WalkRange : 0.8f;
        Navigator.MoveCloseTo(goal, false, range, mayMount: false, preciseEnd: bank);
        Wait(0.5);
    }

    /// <summary>Above a cliff or after a refused landing, let the navigator choose a landing joined to the stand.</summary>
    private void Land(IGameObject me, IGameObject live)
    {
        if (Navigator.Busy) { Status = L("Flying down to the ground"); return; }
        var inFlight = Services.Condition[ConditionFlag.InFlight];
        var alternate = landing.CanTryFloor(inFlight, Navigator.Failure)
            ? Navigator.OpenGroundNear(Catalog.Gather.StandFor(live.BaseId, live.Position)) : null;
        switch (landing.Next(inFlight, me.Position.Y - live.Position.Y > 3f, landingForCordial, floorAvailable: alternate.HasValue))
        {
            case LandingStep.Press:
                Status = inFlight ? L("Landing") : L("Dismounting");
                var am = ActionManager.Instance();
                if (am != null) am->UseAction(ActionType.GeneralAction, LandOrDismount);
                Wait(1.2);
                return;
            case LandingStep.RouteToStand:
                DebugLog.Write("gather", "landing fallback: routing to the node's stand");
                Status = L("Flying down to the node");
                Navigator.MoveTo(Catalog.Gather.StandFor(live.BaseId, live.Position), true, mayMount: false);
                Wait(0.5);
                return;
            case LandingStep.RouteToFloor:
                DebugLog.Write("gather", "landing fallback: trying open ground joined to the stand");
                Status = L("Flying down to the ground");
                Navigator.MoveCloseTo(alternate!.Value, true, 1f, mayMount: false, exactLanding: true);
                Wait(0.5);
                return;
            case LandingStep.Fail:
                LandingFailed(live, inFlight ? L($"Couldn't land next to the {Catalog.ItemName(current!.Value.ItemId)} node.")
                    : L($"Couldn't get off the mount next to the {Catalog.ItemName(current!.Value.ItemId)} node."));
                return;
        }
    }

    /// <summary>
    /// Landing didn't work. When it was only for a cordial (no moves made, still in reach), skip
    /// cordials at this node, wait for the GP on the mount and open from it (the game lands by itself
    /// then); otherwise give the node up.
    /// </summary>
    private void LandingFailed(IGameObject live, string why)
    {
        if (!landingForCordial) { GiveUp(live, why); return; }
        Navigator.Stop();
        noCordialThisVisit = true;
        mustLand = landingForCordial = false;
        landing = default;
        Go(Step.Interact);
    }

    /// <summary>XZ distance: a node above or below still counts as here; landing and walking deal with the height.</summary>
    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>
    /// Marks the known spawn spot at a position, so the next trip skips it. Only the nearest one: two nodes of a group
    /// can stand a couple of yalms apart, and the other one is still to gather.
    /// </summary>
    private void MarkVisitedAt(Vector3 position, bool arrived = true)
    {
        var nearest = SearchSpots(current!.Value.ItemId, node!)
            .Where(s => s.Point != 0 && Across(s.At, position) < 3f).OrderBy(s => Across(s.At, position)).FirstOrDefault();
        if (nearest.Point != 0) spotSearch.Mark(nearest, arrived);
    }

    /// <summary>
    /// Gives up on this node for a while (no landing next to it, or it won't open): its node group is
    /// skipped when choosing, so the run moves on instead of flying straight back to it.
    /// </summary>
    private void GiveUp(IGameObject live, string why)
    {
        Navigator.Stop();
        if (ConfirmEmptySite) { FailedTimedSpot(new(live.BaseId, live.Position), why); return; }
        MarkVisitedAt(live.Position);
        // An unopened quest spawn can be known even when it is still outside the object table.
        skipNodes[live.GameObjectId] = DateTime.UtcNow + GiveUpFor;
        var another = LiveNode() is { } other && Vector3.Distance(other.Position, live.Position) < InView
            || area != null && BasePositions(current!.Value.ItemId, node!).Any(s => s.Point != 0 && !spotSearch.Visited(s));
        if (another) log(L($"{why} Trying another {Catalog.ItemName(current!.Value.ItemId)} node."), false);
        // On the detour it is one node less; the item's own isn't to blame.
        if (another || reviving)
        {
            mustLand = false;
            NextSpot();
            return;
        }
        GiveUpGroup(why);
    }

    /// <param name="forRun">Drop the group for the run now, whatever the give-ups so far.</param>
    private void GiveUpGroup(string why, bool nextOpening = false, bool forRun = false)
    {
        var group = node!.BaseId;
        lastGiveUp = why;
        var times = giveUps[group] = giveUps.GetValueOrDefault(group) + 1;
        if (forRun || times >= MaxGiveUps)
        {
            // The same failure again and again: retrying every 10 minutes would never end.
            abandoned.Add(group);
            log(L($"{why} Not trying this node again in this run."), true);
        }
        else
        {
            log(nextOpening ? L($"{why} Trying other nodes; this one again at a later opening.") : L($"{why} Trying other nodes; this one again in {(int)GiveUpFor.TotalMinutes} min."), false);
            givenUp[group] = DateTime.UtcNow + GiveUpFor;
        }
        mustLand = false;
        Go(Step.Choose, 1);
    }

    private void InteractTick(IGameObject me)
    {
        var live = LiveNode();
        if (live == null || Across(live.Position, me.Position) > NodeHere) { Go(Step.Choose); return; }
        // Drifted out of reach (a landing that slid down a slope): walk up again first.
        if (!CanOpenHere(live, me.Position))
        {
            if (approachWalks < ApproachWalks) { Go(Step.Approach); return; }
            if (AntEggLedge.IsNode(live.BaseId, live.Position))
            {
                GiveUp(live, L($"Couldn't reach the {Catalog.ItemName(current!.Value.ItemId)} node from the bank."));
                return;
            }
        }
        var c = Services.Condition;
        if ((c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted]) && interactTries >= 2)
        {
            // Opening didn't land us (too high, or over ground the game won't land on): land first.
            NoteNotOpened(live, me, "landing first");
            mustLand = true;
            landing = default;
            Go(Step.Approach);
            return;
        }
        if (NeedsGpFirst() is { } gp)
        {
            gpWaitSince ??= DateTime.UtcNow;
            openingSince = null;
            if (core.Config.Run.UseCordials && !noCordialThisVisit && Cordials.AnyInBags)
            {
                if (c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted])
                {
                    // Cordials can't be drunk on a mount. Land only when one will really be drunk (judged
                    // at the GP there'll be when the cooldown ends, before the GP is back by itself) and
                    // the ground below is still in reach of the node; otherwise wait up here and open
                    // from the mount.
                    var regen = GpBudget.RegenPerSecondAt(GameState.JobLevel(GameState.CurrentJob));
                    var regenSeconds = (gp.Need - (int)gp.Have) / regen;
                    var readyIn = Cordials.SecondsUntilReady();
                    var gpThen = (int)(gp.Have + readyIn * regen);
                    var groundInReach = Navigator.NearestPoint(me.Position, 2f, 8f) is { } below && InReach(live.Position, below);
                    if (readyIn < regenSeconds && gpThen < gp.Need && groundInReach
                        && GpBudget.Pick(Cordials.KindsInBags(), gpThen, gp.Need, gp.Max) != null)
                    {
                        mustLand = true;
                        landingForCordial = true;
                        landing = default;
                        Go(Step.Approach);
                        return;
                    }
                }
                else if (GpBudget.Pick(Cordials.Ready(), (int)gp.Have, gp.Need, gp.Max) is { } cordial && Cordials.Drink(cordial))
                {
                    log(L($"Drank a {Cordials.Name(cordial)} (+{cordial.Gp} GP) instead of waiting for GP."), false);
                    Wait(1.5);
                    return;
                }
            }
            Status = L($"Waiting for GP for a full collectable rotation ({gp.Have} of {gp.Need})");
            Wait(1);
            return;
        }
        EndGpWait();
        var goingNow = GpChoice() is { Choice.Skipped: true } now ? now : (ValueTuple<CollectableGpChoice, uint, int>?)null;
        if (goingNow is { } skip && core.Config.Run.UseCordials && !noCordialThisVisit && Cordials.AnyInBags
            && !c[ConditionFlag.InFlight] && !c[ConditionFlag.Mounted]
            && GpBudget.Pick(Cordials.Ready(), (int)skip.Item2, GpBudget.Need(skip.Item3), skip.Item3) is { } quick && Cordials.Drink(quick))
        {
            log(L($"Drank a {Cordials.Name(quick)} (+{quick.Gp} GP) instead of waiting for GP."), false);
            Wait(1.5);
            return;
        }
        // The game kept refusing, from every spot the steps after a refusal reached (nearer, another side): given up, with why.
        if (Interact.Refusal(live) is { } refused) { NoteNotOpened(live, me, "given up"); GiveUp(live, L($"Couldn't open the {Catalog.ItemName(current!.Value.ItemId)} node: {refused}.")); return; }
        openingSince ??= DateTime.UtcNow;
        if (interactTries >= OpenClicks || DateTime.UtcNow - openingSince > OpenFor)
        {
            NoteNotOpened(live, me, "given up");
            GiveUp(live, L($"Couldn't open the {Catalog.ItemName(current!.Value.ItemId)} node."));
            return;
        }
        Status = goingNow is { } going ? L($"Gathering now with {going.Item2} GP, not waiting for the full rotation") : L("Opening the node");
        lastNodePosition = live.Position;
        lastNodeObject = live.GameObjectId;
        lastNodePoint = live.BaseId;
        // Only a click that went out counts: while the steps after a refusal are walked no click goes out, and counting those looks
        // used the tries up before the steps were done (0.35.3 report: the node was given up while the character got off its mount).
        var sent = Interact.TryStart(live);
        if (sent is { } answer)
        {
            interactTries++;
            clickTaken = answer;
        }
        if (sent == true)
            interaction = new GatheringInteraction(lastNodeObject, DateTimeOffset.UtcNow);
        Wait(1.2);
    }

    /// <summary>The game took the last click on the node (which says nothing yet about its window).</summary>
    private bool clickTaken;

    /// <summary>Debug line for a node that didn't open: from where it was clicked and what the game said, which the next steps to it are judged by.</summary>
    private void NoteNotOpened(IGameObject live, IGameObject me, string then)
    {
        var c = Services.Condition;
        var how = c[ConditionFlag.Diving] ? "diving" : c[ConditionFlag.InFlight] ? "in flight" : c[ConditionFlag.Mounted] ? "mounted" : "on foot";
        var said = AnswerWatch.LastRefusal is var row and not 0 ? $"refused with message row {row}" : clickTaken ? "taken, but no window came" : "not taken";
        DebugLog.Write("gather", FormattableString.Invariant($"node not opened after {interactTries} click(s) in {(DateTime.UtcNow - (openingSince ?? DateTime.UtcNow)).TotalSeconds:0.0} s: ")
            + FormattableString.Invariant($"{Across(live.Position, me.Position):0.0} yalms across, the node {live.Position.Y - me.Position.Y:+0.0;-0.0;0.0} up, ")
            + $"{how}, the last click {said}; {then}");
    }

    /// <summary>
    /// A collectable gets the top reward only with the full rotation (Scrutiny, Solid Reason): on a
    /// regular node, wait for that much GP (or the most the job has). Timed nodes would close meanwhile.
    /// </summary>
    /// <summary>Standing at a node until the GP is back (not counted as gathering time).</summary>
    public bool WaitingForGp => gpWaitSince != null;
    private DateTime? gpWaitSince;
    private double gpWaitedThisCycle;

    private void EndGpWait()
    {
        if (gpWaitSince is { } since) gpWaitedThisCycle += (DateTime.UtcNow - since).TotalSeconds;
        gpWaitSince = null;
    }

    // A collectable node visit, measured to learn what one gives, spends and takes.
    private (uint ItemId, uint Gp, int Items, DateTime At)? visitStart;
    /// <summary>When the last node closed; null after a pause, a stop or a wait, so idle time isn't learned.</summary>
    private DateTime? lastVisitEnd;

    /// <summary>GP when the collectable node now open was opened (null when none is open).</summary>
    public uint? VisitStartGp => OnNode ? visitStart?.Gp : null;

    private void OnVisitStart()
    {
        offered = null;
        lastClick = default;
        lastIntegrity = -1;
        stall.Reset();
        itemsAtOpen = current is { } wanted ? GameState.GatheredInBags(wanted.ItemId) : 0;
        nodeBusySince = default;
        rareOpenedAt = node is { OncePerWindow: true } ? GameState.ScheduleNow : null;
        lastRareSwing = false;
        rareSlotsTried.Clear();
        rotationItem = 0;
        EndGpWait();
        if (node != null)
        {
            // It opened: the give-ups and the empty rounds weren't in a row.
            giveUps.Remove(node.BaseId);
            if (current is { } found && !reviving)
            {
                spotSearch.NodeFound(found.ItemId, node.BaseId);
                revival.NodeFound(found.ItemId, node.BaseId);
            }
        }
        LoadNextZone();
        areaRounds = 0;
        visitStart = current is { } cur && !reviving && GameState.GatheredAsCollectable(cur.ItemId) && Services.Objects.LocalPlayer is { } p
            ? (cur.ItemId, p.CurrentGp, GameState.GatheredInBags(cur.ItemId), DateTime.UtcNow)
            : null;
    }

    private void OnVisitEnd()
    {
        var now = DateTime.UtcNow;
        if (visitStart is { } v && Services.Objects.LocalPlayer is { } p)
        {
            var t = core.Config.Timings;
            var gained = GameState.GatheredInBags(v.ItemId) - v.Items;
            if (gained > 0)
            {
                t.CollectablesPerVisit = Math.Clamp(Timings.Blend(t.CollectablesPerVisit, gained), 1, 10);
                t.GpPerCollectableVisit = Math.Clamp(Timings.Blend(t.GpPerCollectableVisit, Math.Max(0, (int)v.Gp - (int)p.CurrentGp)), 0, 1000);
                var inNode = (now - v.At).TotalSeconds;
                if (inNode is >= 3 and <= 180) t.SecondsInCollectableNode = Math.Clamp(Timings.Blend(t.SecondsInCollectableNode, inNode), 3, 180);
                // From the last node closing to this one (travel and the node), waiting for GP left out.
                // Pauses, stops and waits clear lastVisitEnd, so idle time never gets in.
                var cycle = lastVisitEnd is { } last ? (now - last).TotalSeconds - gpWaitedThisCycle : 0;
                if (cycle is >= 10 and <= 240) t.SecondsPerCollectableVisit = Math.Clamp(Timings.Blend(t.SecondsPerCollectableVisit, cycle), 15, 240);
                core.Config.Save();
            }
        }
        visitStart = null;
        lastVisitEnd = now;
        gpWaitedThisCycle = 0;
    }

    /// <summary>The GP decision at a regular collectable node; null when none applies (setting off, not a collectable, timed node).</summary>
    private (CollectableGpChoice Choice, uint Have, int Max)? GpChoice()
    {
        if (!core.Config.Run.WaitForCollectableGp || reviving || node is not { Timed: false } || current is not { } cur || !GameState.GatheredAsCollectable(cur.ItemId)) return null;
        if (Services.Objects.LocalPlayer is not { } p) return null;
        // GP kept for a timed node: no waiting or drinking for GP here; the rotation runs on what may be spent.
        var reserve = Reserve(out _);
        return (CollectableGpDecision.Decide(core.Config.Run.SkipCollectableGpWait, (int)p.CurrentGp, (int)p.MaxGp,
            reserve.Kind == ReserveKind.Kept, reserve.Spendable), p.CurrentGp, (int)p.MaxGp);
    }

    private (uint Have, int Need, int Max)? NeedsGpFirst()
        => GpChoice() is { Choice.Wait: true } g ? (g.Have, g.Choice.Need, g.Max) : null;

    // ------------------------------------------------------------------ inside a node

    /// <summary>Since when the game has been busy at the open node (default: it isn't).</summary>
    private DateTime nodeBusySince;
    private static readonly TimeSpan NodeBusyFor = TimeSpan.FromSeconds(30);

    /// <summary>The game has kept the character from working its open node for <see cref="NodeBusyFor"/>.</summary>
    private bool BusyTooLong()
    {
        if (nodeBusySince == default) nodeBusySince = DateTime.UtcNow;
        return DateTime.UtcNow - nodeBusySince > NodeBusyFor;
    }

    /// <summary>A failure at an open node is only said once the node is closed: whoever hears of it goes on to the next thing from there.</summary>
    private void LeaveAndFail(string why)
    {
        leaving = (new GatheringDeparture(DateTimeOffset.UtcNow, interaction), why);
        Status = L("Leaving the gathering point");
    }

    private void LeaveStuckNode(GatheringDeparture way, string why)
    {
        var action = LeaveNode(way, DateTimeOffset.UtcNow);
        if (action is not (LeaveGathering.Done or LeaveGathering.NeedsReview)) return;
        leaving = null;
        // The player's own window, or one that won't close: theirs to see to.
        NeedsReview = action == LeaveGathering.NeedsReview;
        Fail(NeedsReview ? GatheringDeparture.ManualClose : why);
    }

    private void WorkNode()
    {
        var c = Services.Condition;
        // A slot is a callback to the node's window: never while the game has scene tasks pending or an action runs, and not for ever.
        if (c[ConditionFlag.ExecutingGatheringAction] || c[ConditionFlag.Casting] || Scene.Busy)
        {
            if (BusyTooLong()) { LeaveAndFail(L("The game stayed busy at the node.")); return; }
            Wait(0.1);
            return;
        }
        nodeBusySince = default;
        var masterpiece = CollectableWindow.Open();
        var window = masterpiece == null ? GatheringWindow.Open() : null;
        if (stall.Stuck(masterpiece?.Integrity ?? window?.Integrity ?? 0, masterpiece?.Collectability ?? 0, DateTime.UtcNow))
        {
            LeaveAndFail(L("Nothing happened at the node for a while. Check your bags and the gathering window."));
            return;
        }
        if (extra != null && masterpiece != null) { VisitEnded = true; return; }
        if (masterpiece != null) { lastIntegrity = masterpiece.Integrity; WorkCollectable(masterpiece); return; }
        if (window == null) { Wait(0.1); return; }

        if (lastIntegrity > 0 && window.Integrity > lastIntegrity + 1) plan = null;
        lastIntegrity = window.Integrity;
        var job = GameState.CurrentJob;
        var slots = window.Slots();
        ObserveGatheringSlot?.Invoke(null);
        if (window.Integrity > 1) lastRareSwing = false;
        // Luck of the Pioneer reveals hidden items when the wanted one is hidden.
        var wantHidden = extra == null && !reviving && current is { } cur && Catalog.GatherPoints(cur.ItemId).Any(p => p.Hidden) && slots.All(s => s.ItemId != cur.ItemId);
        if (!wantHidden && visit != null && area == null && extra == null && node is { Timed: true } && OwnsNode)
        {
            switch (stall.TimedSlot(CurrentItem, slots, DateTime.UtcNow))
            {
                case SlotAvailability.Wait:
                    Wait(0.1);
                    return;
                case SlotAvailability.Missing:
                    // This item was missing. Another item at the same point may still be available.
                    SlotMissing = true;
                    FailedItems = TryAgain = [CurrentItem];
                    LeaveAndFail(L($"{Catalog.ItemName(CurrentItem)} didn't appear at this gathering point."));
                    return;
            }
        }
        if (wantHidden && !luckUsed && !window.AnyUnhidden() && GatherActions.Learned(GatherAction.Luck, GameState.JobLevel(job), job))
        {
            luckUsed = true;
            if (GatherActions.Use(GatherAction.Luck, job)) { Wait(0.6); return; }
        }

        bool useSkills;
        GatherSlot? slot;
        if (extra is { } follow)
        {
            // Wait for the previous swing to settle. A bonus discovery gets just one click, never
            // a filler slot, a hidden-item action, a second trip or a retry in a different window.
            var next = follow.Offer.Next(follow.Item, lastClick.Item, DateTime.UtcNow < lastClick.Until, window.Integrity, slots);
            if (next.Wait) { Wait(0.1); return; }
            slot = next.Slot;
            if (slot == null || !FitsCrystalLimit(slot) || !OwnsNode || node == null || node.ClassJobId != job
                || node.TerritoryId != Services.ClientState.TerritoryType || !OnGatheringWorld(node)
                || !RoomForDiscovery)
            { VisitEnded = true; return; }
            useSkills = false;
        }
        else (useSkills, slot) = PickSlot(slots);
        // A pinned Diadem point may never fall back to another slot, even if a different source hides the item.
        if (slot == null || (visit != null && (area != null || !wantHidden) && slot.ItemId != CurrentItem))
        {
            Interact.Close("Gathering");
            lastIntegrity = -1; // left, not used up: it stays where it is
            Wait(1);
            return;
        }
        Status = WithReserveNote(L($"Gathering {Catalog.ItemName(slot.ItemId)}"));
        ObserveGatheringSlot?.Invoke(slot.ItemId);
        if (rotationItem != slot.ItemId)
        {
            rotationItem = slot.ItemId;
            plan = null;
            solving = null;
        }
        void TakeSlot()
        {
            var discovery = visit is { MaximumCollectability: false } && area == null && OwnsNode && slot.Ordinary && slot.ItemId == CurrentItem;
            offered = discovery ? GatheringOffer.After(lastNodePoint, window.Integrity, slot, slots) : null;
            lastRareSwing = rareOpenedAt.HasValue && interaction.Confirmed && !slot.Collectable && window.Integrity == 1;
            lastClick = new(slot.ItemId, DateTime.UtcNow.AddSeconds(3), discovery ? window.Integrity : null);
            window.Gather(slot.Index);
            if (rareOpenedAt.HasValue) rareSlotsTried.Add(slot.ItemId);
        }
        if (visit != null || !useSkills || slot.Collectable)
        {
            TakeSlot();
            Wait(0.5);
            return;
        }

        // Wise to the World after Solid Reason's proc: integrity back for free; plan again.
        if (window.Integrity < window.MaxIntegrity && GatherActions.HasStatus(GatherActions.EurekaMoment)
            && GatherActions.Learned(GatherAction.Wise, GameState.JobLevel(job), job))
        {
            plan = null;
            if (GatherActions.Use(GatherAction.Wise, job)) { Wait(0.6); return; }
        }

        if (plan == null)
        {
            solving ??= GatherSolver.SolveAsync(SolverInput(slot, window, node?.Timed ?? false));
            if (!solving.IsCompleted) { Status = L("Working out the best actions"); Wait(0.05); return; }
            plan = solving.IsCompletedSuccessfully ? solving.Result.GetEnumerator() : Enumerable.Empty<GatherAction>().GetEnumerator();
            solving = null;
        }
        if (!plan.MoveNext())
        {
            // Plan used up (integrity left over, e.g. after a proc): gather, and plan again next time.
            plan = null;
            TakeSlot();
            Wait(0.5);
            return;
        }
        if (plan.Current == GatherAction.Gather)
        {
            TakeSlot();
            Wait(0.5);
            return;
        }
        if (!GatherActions.Use(plan.Current, job)) TakeSlot();
        Wait(0.6);
    }

    private static bool FitsCrystalLimit(GatherSlot s) => !Items.IsCrystal(s.ItemId) || GameState.BagCount(s.ItemId) + Math.Max(1, s.Yield) <= MostCrystals;

    /// <summary>
    /// The slot to take: spread a rare node's swings across the order, otherwise prefer the current item;
    /// with nothing needed any more the node is still gathered to the end (the wanted item, crystals,
    /// anything else). UseSkills is false for leftovers.
    /// </summary>
    private (bool UseSkills, GatherSlot? Slot) PickSlot(List<GatherSlot> slots)
    {
        bool Needed(GatherSlot s) => targets.Any(t => t.ItemId == s.ItemId && left(t) > 0);
        bool Wanted(GatherSlot s) => Needed(s) && FitsCrystalLimit(s);
        // No node can bring it any more: without this the run would go from node to node for it.
        foreach (var s in slots)
            if (Needed(s) && !FitsCrystalLimit(s)) fullAt[s.ItemId] = GameState.BagCount(s.ItemId);
        if (rareOpenedAt.HasValue && visit == null)
        {
            var wanted = from s in slots
                         join t in targets on s.ItemId equals t.ItemId
                         where FitsCrystalLimit(s)
                         select (s.ItemId, left(t), s.Yield);
            var item = TimedNodeWindows.PickItem(wanted, rareSlotsTried, current?.ItemId ?? 0);
            if (item != 0) return (true, slots.First(s => s.ItemId == item));
        }
        if (current is { } cur && slots.FirstOrDefault(s => s.ItemId == cur.ItemId && Wanted(s)) is { } mine) return (true, mine);
        if (slots.FirstOrDefault(Wanted) is { } other) return (true, other);
        if (!reviving && current is { } c2 && slots.FirstOrDefault(s => s.ItemId == c2.ItemId && FitsCrystalLimit(s)) is { } same)
            return (false, same);
        var take = NodeRevival.Filler(slots.Where(s => !s.Collectable).Select(s => s.ItemId).ToList(), Items.IsCrystal,
            i => GameState.BagCount(i, false), roomForNew: !reviving || Stock.FreeSlots() > core.Config.Security.MinFreeSlots + 1);
        return (false, take == 0 ? null : slots.First(s => s.ItemId == take));
    }

    private GatherSolverInput SolverInput(GatherSlot slot, GatheringWindow window, bool timedNode)
    {
        var glvl = (int)(Catalog.GatherPoints(slot.ItemId).FirstOrDefault()?.GatheringItemLevel ?? 0);
        var input = NodeInput.For(slot, window, timedNode, Catalog.Gather.BaseStats(glvl), Items.IsCrystal(slot.ItemId));
        return input with { Gp = Math.Min(input.Gp, Reserve(out _).Spendable) };
    }

    // ------------------------------------------------------------------ GP kept for the next timed node

    /// <summary>The plan's timed item whose window opens first, and in how long; null when none is up (set by the order run).</summary>
    public Func<Func<uint, bool>, (uint ItemId, TimeSpan OpensIn)?>? NextTimedWindow { get; set; }
    private (DateTime At, uint Gp, GpReserve Reserve, string? Note) reserveAt;

    /// <summary>
    /// What a regular node may spend while a timed node of the plan opens soon (see <see cref="TimedGpReserve"/>); the current GP
    /// otherwise, and always on a timed node. Looked at once a second.
    /// </summary>
    private GpReserve Reserve(out string? note)
    {
        note = null;
        if (Services.Objects.LocalPlayer is not { } p) return GpReserve.Free(0);
        var gp = (int)p.CurrentGp;
        if (!core.Config.Run.KeepGpForTimedNodes || node is not { Timed: false } || NextTimedWindow == null) return GpReserve.Free(gp);
        var now = DateTime.UtcNow;
        if (now - reserveAt.At < TimeSpan.FromSeconds(1) && reserveAt.Gp == gp) { note = reserveAt.Note; return reserveAt.Reserve; }
        var reserve = GpReserve.Free(gp);
        // The earliest window among the items this job gathers at a timed node: another job's earlier node must not hide it.
        var job = GameState.CurrentJob;
        if (NextTimedWindow(item => HasTimedPoint(item, job)) is { } next && TimedRotationNeed(next.ItemId, (int)p.MaxGp) is { } need)
        {
            reserve = TimedGpReserve.Decide(true, next.OpensIn, need, gp, (int)p.MaxGp, GpBudget.RegenPerSecondAt(GameState.JobLevel(job)));
            var opens = (now + (next.OpensIn > TimeSpan.Zero ? next.OpensIn : TimeSpan.Zero)).ToLocalTime().ToString("t", Culture);
            note = reserve.Kind switch
            {
                ReserveKind.Kept => L($"keeping {reserve.Kept} GP for the timed node at {opens}"),
                ReserveKind.Unaffordable => L("timed node needs more GP than you have, no reserve kept"),
                _ => null,
            };
        }
        reserveAt = (now, (uint)gp, reserve, note);
        return reserve;
    }

    /// <summary>The status with the reserve's note after it, when there is one.</summary>
    private string WithReserveNote(string status)
    {
        Reserve(out var note);
        return note == null ? status : $"{status} ({note})";
    }

    /// <summary>
    /// GP the best rotation of the timed item needs with full GP, for the job on now (cached per item, job, level, maximum GP,
    /// Gathering and Perception); null when that job doesn't gather it at a timed node, or while the answer isn't known yet
    /// (the solve runs on a pool thread and is never waited for; one that runs over <see cref="NeedSolveLimit"/> stays unknown).
    /// </summary>
    private int? TimedRotationNeed(uint item, int maxGp)
    {
        var job = GameState.CurrentJob;
        var points = Catalog.GatherPoints(item);
        if (!HasTimedPoint(item, job)) return null;
        var level = GameState.JobLevel(job);
        var stats = GameState.LiveStats(Discipline.Land);
        var key = (item, job, level, maxGp, stats[0], stats[1]);
        if (!timedNeeds.TryGetValue(key, out var solve))
        {
            var glvl = (int)(points.FirstOrDefault()?.GatheringItemLevel ?? 0);
            var input = NodeInput.TimedAhead(Catalog.Gather.BaseStats(glvl), Items.IsCrystal(item));
            var cts = new CancellationTokenSource(NeedSolveLimit);
            solve = GatherSolver.SolveAsync(input, cts.Token).ContinueWith(
                t => TimedGpReserve.RotationNeed(t.Result, input.Learned, input.GpRegenPerHit), TaskScheduler.Default);
            solve.ContinueWith(t =>
            {
                cts.Dispose();
                if (!t.IsCompletedSuccessfully)
                    DebugLog.Write("gather", $"timed node reserve: the rotation need of item {item} (job {job}, level {level}) wasn't solved ({(t.IsFaulted ? "faulted" : "over the limit")}); no GP is kept for it");
            }, TaskScheduler.Default);
            timedNeeds[key] = solve;
        }
        return solve.IsCompletedSuccessfully ? solve.Result : null;
    }

    private bool HasTimedPoint(uint item, uint job) => Catalog.GatherPoints(item).Any(pt => pt.Timed && pt.ClassJobId == job);

    private static readonly TimeSpan NeedSolveLimit = TimeSpan.FromSeconds(5);
    private readonly Dictionary<(uint Item, uint Job, int Level, int MaxGp, int Gathering, int Perception), Task<int>> timedNeeds = new();

    private void WorkCollectable(CollectableWindow w)
    {
        ObserveGatheringSlot?.Invoke(w.ItemId);
        var p = Services.Objects.LocalPlayer!;
        var job = GameState.CurrentJob;
        var level = GameState.JobLevel(job);
        if (w.Integrity <= 0) { Wait(0.2); return; }
        var spendable = Math.Min((int)p.CurrentGp, Reserve(out _).Spendable);
        if (!collectableFull) collectableFull = spendable >= CollectableRotation.FullRotationGp;
        var target = targets.FirstOrDefault(t => t.ItemId == w.ItemId);
        var itemsLeft = target.ItemId != 0 ? left(target) : 1;
        var (low, mid, high) = (w.Low, w.Mid, w.High);
        if (visit is { MaximumCollectability: true })
        {
            if (w.MaximumCollectability <= 0) { Wait(0.1); return; }
            low = mid = high = w.MaximumCollectability;
        }
        else if (low == 0 && mid == 0 && high == 0 && FallbackCollectability?.Invoke(w.ItemId) is > 0 and var aim) low = mid = high = aim;
        var state = new CollectableState(w.Collectability, w.Integrity, w.MaxIntegrity, w.ScourGain, w.MeticulousGain, w.BrazenGainMax,
            low, mid, high, spendable, level,
            GatherActions.HasStatus(GatherActions.EurekaMoment), GatherActions.HasStatus(GatherActions.Status(GatherAction.Scrutiny)),
            GatherActions.HasStatus(GatherActions.CollectorsHighStandard), GatherActions.HasStatus(GatherActions.CollectorsStandard), itemsLeft);
        ObserveCollectability?.Invoke(w.ItemId, state);
        var next = CollectableRotation.Next(state, GatherActions.ForCollectables(job), collectableFull);
        Status = WithReserveNote(L($"Collectable {Catalog.ItemName(w.ItemId)}: {w.Collectability}"));
        if (w.Integrity > 1) lastRareSwing = false;
        if (!GatherActions.Use(next, job))
        {
            next = GatherAction.Collect;
            if (!GatherActions.Use(next, job)) { Wait(0.6); return; }
        }
        lastRareSwing = interaction.Confirmed && rareOpenedAt.HasValue && CollectableRotation.CanExhaust(state.Integrity, next);
        Wait(0.6);
    }

    // ------------------------------------------------------------------ learning positions

    private DateTime nextLearn;

    /// <summary>Remembers where gathering points were seen (kept on this PC only, never uploaded).</summary>
    private void LearnVisibleNodes()
    {
        if (DateTime.UtcNow < nextLearn) return;
        nextLearn = DateTime.UtcNow.AddSeconds(3);
        var data = Catalog.Gather;
        var any = false;
        foreach (var o in Services.Objects.Where(o => o.ObjectKind == ObjectKind.GatheringPoint && o.IsTargetable))
            any |= data.Learn(o.BaseId, o.Position);
        if (any) data.SaveLearned();
    }

    private void Fail(string message)
    {
        CancelTour();
        instanceTrip.Cancel();
        Failure = message;
        Status = message;
        travel.Cancel();
        Navigator.Stop();
        step = Step.Idle;
    }

    private void CancelTour()
    {
        nodeTimes?.Cancel();
        nodeTimes = null;
        comparedFrom = null;
        flyingOn = false;
    }

    private void Go(Step next, double wait = 0)
    {
        if (next != Step.CompareSpots) CancelTour();
        if (next == Step.Gear && node is { Timed: true }) timedGear.Reset();
        if (next == Step.Gear) gearCombatTime = default;
        if (next != Step.Interact) EndGpWait();
        nodeBusySince = default;
        step = next;
        stepSince = DateTime.UtcNow;
        Wait(wait);
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
