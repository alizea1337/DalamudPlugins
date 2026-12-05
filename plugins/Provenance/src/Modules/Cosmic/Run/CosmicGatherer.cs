using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Logic;
using Provenance.Modules.Cosmic.Game;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>
/// The gatherer's half of a two-class mission: gather a raw material from the nodes the mission puts up around its
/// map marker (miner, botanist), or fish it at the hole's recorded stands with the mission's bait (fisher, through the
/// plugin's angler: only one activity is under way at a time). It ends once the Cosmopouch holds the amount asked for.
/// Ticked on the framework thread.
/// </summary>
internal sealed unsafe class CosmicGatherer
{
    private enum Step { Idle, Start, ToArea, Prospect, FindNode, ToNode, Open, Gathering, ToStand, Land, Fishing, Settle, Done, Failed }

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly Travel travel = new();
    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;
    private uint item;
    private int wanted;
    private CosmicMission mission = null!;
    private ulong nodeId;
    private uint nodeBase;
    private GatheringDeparture? departure;
    private IGameObject? Node => nodeId != 0 && Services.Objects.SearchById(nodeId) is { ObjectKind: ObjectKind.GatheringPoint } found &&
        found.BaseId == nodeBase ? found : null;
    private FishingSpotInfo? fishingSpot;
    private readonly HashSet<ulong> visited = new();
    private int searches;
    private int stand;
    /// <summary>The plugin's rod-fishing session runner.</summary>
    private readonly Angler rod;
    private readonly FishingGearOwnership gear = new();
    /// <summary>The angler once this gatherer has fished with it (null before: nothing of this gatherer's to stop or reel in).</summary>
    private Angler? angler;
    /// <summary>At a point with no gathering window showing since then (null: a window is there).</summary>
    private DateTime? noWindowSince;
    /// <summary>The collectable window's attempts last seen (-1: none open), and since when they haven't changed.</summary>
    private int collectableAttempts = -1;
    private DateTime collectableSince;
    /// <summary>Stopped while fishing: the rod still has to come in (see <see cref="WindDown"/>).</summary>
    private bool windingDown;
    private DateTime windDownUntil;

    public CosmicGatherer(CoreContext core, Action<string, bool> log, Angler angler)
    {
        this.core = core;
        this.log = log;
        rod = angler;
    }

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public CosmicGatherFailure FailureKind { get; private set; }
    public bool Interrupted => FailureKind.InterruptsTwoClass();
    public bool Finished => step is Step.Done or Step.Failed;
    public bool WindingDown => windingDown || departure != null;
    public bool ReelingIn => windingDown;
    private bool OurRod => rod.Active && rod.BelongsTo(gear);
    private readonly StellarGatheringSession gathering = new();
    private StellarSession session => gathering.Mission;
    private CosmicReadWait readWait = new();
    private bool InMission => session.Active(StellarPlayer.Read());
    private bool AtFishery => InMission && mission.ClassJob == FishAccess.Fisher;
    private void ObserveGear() => gear.Observe(DateTime.UtcNow, rod.RodOut, false, Services.Condition[ConditionFlag.Gathering]);

    /// <summary>Gathers (or fishes) until the Cosmopouch holds <paramref name="target"/> of <paramref name="itemId"/>.</summary>
    public void Begin(CosmicMission m, uint itemId, int target, ulong character)
    {
        mission = m;
        gathering.Begin(new(character, m.Planet.Territory(), m.Id, m.ClassJob));
        readWait = new();
        FailureKind = CosmicGatherFailure.Work;
        item = itemId;
        wanted = target;
        Failure = null;
        step = Step.Start;
    }

    private void Start()
    {
        gear.Clear();
        visited.Clear();
        nodeId = 0;
        fishingSpot = null;
        noWindowSince = null;
        searches = 0;
        stand = 0;
        if (Have >= wanted) { step = Step.Done; return; }
        if (mission.ClassJob == 18) { StartFishing(); return; }
        if (mission.Marker is not { } marker) { Fail(L("The mission's map marker wasn't found.")); return; }
        travel.GoTo(L("the mission area"), mission.Planet.Territory(), new Vector2(marker.X, marker.Z), MathF.Max(15, marker.Radius * 0.5f), null);
        step = Step.ToArea;
        Status = L("Going to the mission area");
    }

    public void Cancel()
    {
        travel.Cancel();
        if (InMission && mission.ClassJob is 16 or 17 && (gathering.Opening.Confirmed || gathering.Opening.PendingUntil > DateTimeOffset.UtcNow))
            departure ??= new GatheringDeparture(DateTimeOffset.UtcNow, gathering.Opening);
        // Only a session of this gatherer's own (the angler is shared with the fisher's own missions, which wind theirs down themselves).
        if (AtFishery) ObserveGear();
        if (AtFishery && !gear.Foreign && (OurRod || gear.MayRelease(FishingGear.Rod)))
        {
            if (OurRod) rod.RequestStop();
            if (!windingDown) windDownUntil = DateTime.UtcNow.AddSeconds(30);
            windingDown = true;
        }
        else Release();
        if (!Finished) step = Step.Idle;
    }

    /// <summary>After a stop mid-fishing: keeps the angler going until the line is in, then stows the rod.</summary>
    public void WindDown()
    {
        if (departure != null)
        {
            if (!InMission) { departure = null; return; }
            var action = Gatherer.LeaveNode(departure, DateTimeOffset.UtcNow);
            if (action == LeaveGathering.NeedsReview) log(GatheringDeparture.ManualClose, true);
            if (action is LeaveGathering.Done or LeaveGathering.NeedsReview) departure = null;
        }
        if (!windingDown) return;
        if (!AtFishery) { Release(); return; }
        ObserveGear();
        if (gear.Foreign || rod.Active && !OurRod) { Release(); return; }
        if (OurRod && DateTime.UtcNow < windDownUntil) { rod.Tick(); return; }
        if (OurRod) rod.Stop(now: true);
        if (gear.MayRelease(FishingGear.Rod) && rod.RodOut && DateTime.UtcNow < windDownUntil.AddSeconds(5))
        {
            if (!Scene.Busy && DateTime.UtcNow >= waitUntil) { RodGame.Use(FishingIds.Quit); Wait(1); }
            return;
        }
        Release();
    }

    public void Release()
    {
        if (OurRod) rod.Stop(now: true);
        gear.Clear();
        windingDown = false;
    }

    /// <summary>What's gathered so far: in the bags or the Cosmopouch.</summary>
    private int Have => mission.Is(MissionKind.Critical) ? GameState.PouchCount(item) : GameState.BagCount(item);

    public void Tick()
    {
        if (Finished || step == Step.Idle) return;
        var observation = StellarPlayer.Observe(session, readWait, out _);
        if (observation == StellarObservation.Wait) return;
        if (observation != StellarObservation.Active)
        {
            Fail(observation == StellarObservation.Unavailable ? L("The mission data could not be read in time.") : L("The current planet, class or active mission changed."),
                observation is StellarObservation.Changed or StellarObservation.Unavailable ? CosmicGatherFailure.SessionChanged : CosmicGatherFailure.Work);
            return;
        }
        if (mission.ClassJob == 18)
        {
            ObserveGear();
            if (gear.Foreign || rod.Active && !OurRod) { Fail(L("Another fishing session took control of the rod."), CosmicGatherFailure.ForeignRod); return; }
        }
        else
        {
            var open = Game.Cosmic.GatheringWindowOpen || Services.Condition[ConditionFlag.Gathering];
            var access = gathering.Opening.Observe(DateTimeOffset.UtcNow, open, Services.Targets.Target?.GameObjectId);
            if (access == NodeAccess.Foreign) { Fail(GatheringDeparture.ManualClose, CosmicGatherFailure.ForeignNode); return; }
            if (access == NodeAccess.Pending) return;
        }
        if (DateTime.UtcNow < waitUntil) return;
        switch (step)
        {
            case Step.Start: Start(); return;
            case Step.ToArea:
            case Step.ToNode:
            case Step.ToStand:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Couldn't get there.")); return; }
                if (travel.Current != Travel.State.Arrived) return;
                step = step switch { Step.ToArea => Step.Prospect, Step.ToNode => Step.Open, _ => Step.Land };
                deadline = DateTime.UtcNow.AddSeconds(8);
                return;
            case Step.Land: Land(); return;
            case Step.Settle: Settle(); return;
            case Step.Prospect: Prospect(); return;
            case Step.FindNode: FindNode(); return;
            case Step.Open: Open(); return;
            case Step.Gathering: Gathering(); return;
            case Step.Fishing: Fishing(); return;
        }
    }

    // ------------------------------------------------------------------ gathering (miner, botanist)

    /// <summary>The mission warns when Prospect or Triangulate is off: the nodes only show with it.</summary>
    private void Prospect()
    {
        var job = GameState.CurrentJob;
        var (action, status) = GatherActions.Prospect(job);
        if (!GatherActions.HasStatus(status) && GameState.CanUse(ActionType.Action, action)) GatherActions.Use(action);
        step = Step.FindNode;
        Wait(1);
    }

    private void FindNode()
    {
        if (Have >= wanted) { Done(); return; }
        var marker = mission.Marker!;
        var center = new Vector2(marker.X, marker.Z);
        var node = Services.Objects
            .Where(o => o.ObjectKind == ObjectKind.GatheringPoint && o.IsTargetable && !visited.Contains(o.GameObjectId)
                        && Vector2.Distance(new Vector2(o.Position.X, o.Position.Z), center) <= marker.Radius + 40)
            .OrderBy(o => Interact.Distance(o))
            .FirstOrDefault();
        if (node == null)
        {
            // None in view: try another part of the area (the nodes show within about a hundred yalms).
            if (++searches > 6) { Fail(L("No gathering points showed up in the mission area.")); return; }
            visited.Clear();
            var angle = searches * 2.1f;
            var to = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * marker.Radius * 0.6f;
            travel.GoTo(L("the mission area"), mission.Planet.Territory(), to, 15, null);
            step = Step.ToArea;
            Status = L("Looking for the mission's gathering points");
            return;
        }
        searches = 0;
        nodeId = node.GameObjectId;
        nodeBase = node.BaseId;
        gathering.Opening = new();
        travel.GoTo(L("a gathering point"), mission.Planet.Territory(), new Vector2(node.Position.X, node.Position.Z), 2.5f, () => Node?.Position, variedEnd: true);
        step = Step.ToNode;
        Status = L("Going to a gathering point");
    }

    private void Open()
    {
        if (GatheringWindow.Open() != null)
        {
            step = Step.Gathering; Wait(0.4); return;
        }
        var node = Node;
        if (DateTime.UtcNow > deadline || node == null || !node.IsTargetable)
        {
            if (node != null) visited.Add(node.GameObjectId);
            step = Step.FindNode;
            return;
        }
        if (Services.Condition[ConditionFlag.Mounted])
        {
            ActionManager.Instance()->UseAction(ActionType.GeneralAction, 23);
            Wait(1.2);
            return;
        }
        if (Scene.Busy || Interact.IsOpen("Talk") || Interact.IsOpen("SelectYesno")) return;
        if (Interact.With(node)) gathering.Opening = new GatheringInteraction(nodeId, DateTimeOffset.UtcNow);
        Status = L("Opening the gathering point");
        Wait(1);
    }

    private void Gathering()
    {
        var node = Node;
        // A collectable window instead of the plain one (the item came up as a collectable): collect it as it is. Still
        // open with no attempts changing for 12 s: close it and move on.
        if (CollectableWindow.Open() is { } masterpiece)
        {
            if (masterpiece.ItemId != item) { Fail(L("Another collectable is open.")); return; }
            noWindowSince = null;
            if (masterpiece.Integrity != collectableAttempts) { collectableAttempts = masterpiece.Integrity; collectableSince = DateTime.UtcNow; }
            if ((DateTime.UtcNow - collectableSince).TotalSeconds > 12)
            {
                Services.Log.Debug("Two-class gathering: the collectable window made no progress for 12 s; moving on");
                Interact.Close("GatheringMasterpiece");
                Interact.Close("Gathering");
                collectableAttempts = -1;
                if (node != null) visited.Add(node.GameObjectId);
                step = Step.FindNode;
                Wait(1);
                return;
            }
            if (masterpiece.Integrity > 0) GatherActions.Use(GatherAction.Collect, GameState.CurrentJob);
            Wait(0.8);
            return;
        }
        collectableAttempts = -1;
        var window = GatheringWindow.Open();
        if (window == null)
        {
            // The point is spent (or closed): the next one, unless that's enough. Still at the point with no window
            // there (another window on top): a moment, then close what's open and move on, rather than wait for ever.
            if (Services.Condition[ConditionFlag.Gathering])
            {
                noWindowSince ??= DateTime.UtcNow;
                var waited = (DateTime.UtcNow - noWindowSince.Value).TotalSeconds;
                if (waited < 6) { Wait(0.3); return; }
                Interact.Close("GatheringMasterpiece");
                Interact.Close("Gathering");
                if (waited < 12) { Wait(0.5); return; }
                Services.Log.Debug("Two-class gathering: no gathering window for 12 s at a point; moving on");
            }
            noWindowSince = null;
            if (node != null) visited.Add(node.GameObjectId);
            step = Step.FindNode;
            Wait(0.5);
            return;
        }
        noWindowSince = null;
        if (Have >= wanted) { Interact.Close("Gathering"); Done(); return; }
        if (Services.Condition[ConditionFlag.ExecutingGatheringAction]) { Wait(0.2); return; }
        var slot = window.Slots().FirstOrDefault(s => s.ItemId == item);
        if (slot == null)
        {
            // Not this point's item: leave it.
            if (node != null) visited.Add(node.GameObjectId);
            Interact.Close("Gathering");
            step = Step.FindNode;
            Wait(0.8);
            return;
        }
        Status = L($"Gathering ({Have} of {wanted})");
        if (!Scene.Busy) window.Gather(slot.Index);
        Wait(1.2);
    }

    // ------------------------------------------------------------------ fishing (fisher)

    private void StartFishing()
    {
        var gather = core.Plans.Catalog?.Gather;
        var fish = gather?.Fish(item);
        fishingSpot ??= fish?.Spots.Select(id => gather!.Spot(id)).FirstOrDefault(s => s != null && s.TerritoryId == mission.Planet.Territory() && s.Stands.Count > 0);
        if (mission.Is(MissionKind.Critical) && fish != null && CosmicRoutes.Table.FishingAt(mission.MapMarker) is { Stands.Count: > 0 } area &&
            area.Territory == mission.Planet.Territory() && fish.Spots.Select(id => gather!.Spot(id)).FirstOrDefault(s => s?.TerritoryId == area.Territory) is { } hole)
            fishingSpot = hole with { Stands = area.Stands.Select(p => (p.Position.X, p.Position.Y, p.Position.Z, FisherStands.Facing(p))).ToArray() };
        var spot = fishingSpot;
        if (fish == null || spot == null) { Fail(L("No recorded place to stand is known for this fish.")); return; }
        var s = spot.Stands[stand % spot.Stands.Count];
        travel.GoTo(L("the fishing hole"), spot.TerritoryId, new Vector2(s.X, s.Z), 1.2f, () => new Vector3(s.X, s.Y, s.Z));
        step = Step.ToStand;
        Status = L("Going to the fishing hole");
    }

    /// <summary>Off the mount and facing the water before the first cast; another stand when the line can't be cast here.</summary>
    private void Land()
    {
        if (Services.Condition[ConditionFlag.Mounted])
        {
            ActionManager.Instance()->UseAction(ActionType.GeneralAction, 23);
            Status = L("Getting off the mount");
            Wait(1.2);
            return;
        }
        var s = fishingSpot!.Stands[stand % fishingSpot.Stands.Count];
        if (Services.Objects.LocalPlayer is { } me) ((GameObjectStruct*)me.Address)->SetRotation(s.Facing);
        if (!Angler.CanCastHere())
        {
            if (DateTime.UtcNow < deadline) { Wait(0.3); return; }
            if (++stand > 6) { Fail(L("The line couldn't be cast at any of the hole's stands.")); return; }
            StartFishing();
            return;
        }
        step = Step.Fishing;
        BeginAngling();
    }

    private void BeginAngling()
    {
        var gather = core.Plans.Catalog!.Gather;
        var fish = gather.Fish(item)!;
        var spot = fishingSpot!;
        var s = spot.Stands[stand % spot.Stands.Count];
        if (Services.Objects.LocalPlayer is { } me) ((GameObjectStruct*)me.Address)->SetRotation(s.Facing);
        angler = rod;
        var bait = mission.Bait != 0 ? mission.Bait : fish.Bait;
        angler.Begin(new AnglerJob(fish, spot, gather.WeatherTable(spot.TerritoryId), bait, gather.Fish, () => wanted - Have,
            core.Config.Fishing.UseBuffs, false) { SpotFish = gather.FishAt(spot.Id), FallbackBait = 0, Ownership = gear });
        Status = L("Fishing");
    }

    private void Fishing()
    {
        if (angler == null) { Fail(L("Fishing didn't start.")); return; }
        angler.Tick();
        Status = L($"Fishing ({Have} of {wanted})");
        if (angler.Active) return;
        if (Have >= wanted) { Done(); return; }
        switch (angler.Signal)
        {
            case AnglerSignal.Wary:
            case AnglerSignal.Amiss:
            case AnglerSignal.CantCast:
                // Another stand of the hole.
                if (++stand > 6) { Fail(L("Couldn't keep fishing at this hole.")); return; }
                StartFishing();
                return;
            case AnglerSignal.NoBait:
                Fail(L("The mission's bait ran out."));
                return;
            default:
                Fail(angler.Failure ?? L("Fishing stopped."));
                return;
        }
    }

    private void Done()
    {
        Status = L("Putting the tools away");
        step = Step.Settle;
        deadline = DateTime.UtcNow.AddSeconds(12);
        Wait(0.5);
    }

    private void Settle()
    {
        var c = Services.Condition;
        if (gathering.Opening.Confirmed && GatheringWindow.Open() != null) Interact.Close("Gathering");
        if (OurRod && DateTime.UtcNow < deadline) { rod.Tick(); Wait(0.2); return; }
        if (OurRod) rod.Stop(now: true);
        if (gear.MayRelease(FishingGear.Rod) && c[ConditionFlag.Fishing] && DateTime.UtcNow < deadline && !Scene.Busy)
        { RodGame.Use(FishingIds.Quit); Wait(1); return; }
        if ((c[ConditionFlag.Gathering] || c[ConditionFlag.ExecutingGatheringAction] || c[ConditionFlag.Fishing]) && DateTime.UtcNow < deadline) { Wait(0.3); return; }
        Status = L("Gathered");
        step = Step.Done;
        Wait(1.5);
    }

    private void Fail(string why, CosmicGatherFailure kind = CosmicGatherFailure.Work)
    {
        FailureKind = kind;
        travel.Cancel();
        Release();
        Failure = why;
        step = Step.Failed;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
