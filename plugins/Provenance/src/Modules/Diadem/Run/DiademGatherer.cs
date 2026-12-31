using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers.Fishing;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Game;
using Provenance.Modules.Diadem.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Run;

/// <summary>One raw material order inside the Diadem. Workers own the window or rod, including its release.</summary>
internal sealed class DiademGatherer(CoreContext core)
{
    public static CatalogPart GameData { get; } = CatalogPart.FromCatalog(DiademResources.Read);
    public static IReadOnlyList<DiademTarget> Targets(GameCatalog catalog) => catalog.Part<DiademResources>().Targets;
    private static readonly IReadOnlySet<uint> NoReductions = new HashSet<uint>();
    private DiademTarget? target;
    private SkysteelRoute? relic;
    private Gatherer? land;
    private Fisher? rod;
    private GatheringDeparture? departure;
    private DiademPick? pick;
    private DiademNodes? route;
    private DateTime started, nodeBy, noProgressBy, augerSettled, recheckAt;
    private DateTime? waitingSince, fightSince;
    private DateTime lastWait;
    private int startingCount, amount, nodeStart, lastCount, searches;
    private bool sawNode, stopping, releasing, cloudedDepleted, augerUsed, forScore;
    private string weatherName = "";

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool Finished => target == null;
    public bool ReelingIn => releasing;
    public bool Fishing => target?.Job == FishAccess.Fisher;
    public bool CloudedDepleted => cloudedDepleted;
    public bool Unavailable { get; private set; }
    public bool SafetyStop { get; private set; }

    public void Start(DiademTarget selected, int quantity, bool forScore = false, SkysteelRoute? relic = null)
    {
        if (!Finished) return;
        Failure = null;
        Unavailable = cloudedDepleted = SafetyStop = false;
        // The scene that plays on entering is waited out by Tick; refusing here skipped the class and left the duty at once (0.58.0 report).
        if (!DiademSafety.MayStart(Services.Framework.IsInFrameworkUpdateThread && DiademAccess.Inside, Services.Objects.LocalPlayer is { IsDead: false },
                Services.Condition[ConditionFlag.LoggingOut], BusyFlag() != null)
            || core.Plans.Catalog is not { } catalog) { FailStart(L("Enter the Diadem before gathering.")); return; }
        var known = relic?.Target ?? Targets(catalog).FirstOrDefault(t => t.ItemId == selected.ItemId);
        if (known == null || known.ItemId != selected.ItemId || quantity < 1) { FailStart(L("Choose a Diadem material and an amount to gather.")); return; }
        if (GameState.JobLevel(known.Job) < Math.Max(10, known.Level)) { FailStart(L($"This material needs gatherer level {Math.Max(10, known.Level)}.")); return; }
        if (GameState.CurrentJob != known.Job && GameState.BestGearset(known.Job) < 0) { FailStart(L("Save a gearset for this gathering job.")); return; }
        if (core.Angler.Active || Fisher.GearInUse || Interact.IsOpen("Gathering") || Interact.IsOpen("GatheringMasterpiece"))
        { SafetyStop = true; FailStart(L("Finish your current gathering or fishing interaction first.")); return; }
        target = known;
        this.relic = relic;
        this.forScore = forScore;
        amount = quantity;
        startingCount = lastCount = GameState.BagCount(known.ItemId);
        started = DateTime.UtcNow;
        noProgressBy = started.AddMinutes(30);
        stopping = releasing = augerUsed = false;
        augerSettled = default;
        searches = 0;
        waitingSince = fightSince = null;
        route = null;
        weatherName = known.Weather == 0 ? "" : Services.Data.GetExcelSheet<Weather>().GetRowOrDefault(known.Weather)?.Name.ExtractText() ?? L("umbral weather");
        Status = L($"Looking for {known.Name}");
    }

    public void Tick()
    {
        if (target is not { } goal) return;
        var now = DateTime.UtcNow;
        var busy = BusyFlag();
        if (busy == null && !releasing && departure == null && land == null && rod == null && Scene.Busy)
            busy = "scene";
        // A wait is one unbroken run of scene frames; a gap (the run skipped this worker while loading) starts it again.
        if (waitingSince != null && now - lastWait > TimeSpan.FromSeconds(2)) waitingSince = null;
        var verdict = DiademSafety.Classify(Services.Framework.IsInFrameworkUpdateThread && DiademAccess.Inside,
            Services.Objects.LocalPlayer is { IsDead: false }, Services.Condition[ConditionFlag.LoggingOut], busy != null, now, waitingSince);
        // Only a gatherer with no worker yet waits (the scene right after entering, for one). Once a worker travels,
        // gathers or casts, its own timers keep running, so a scene then still stops the run as before.
        if (verdict == DiademSafety.Verdict.Wait && (releasing || departure != null || land != null || rod != null))
            verdict = DiademSafety.Verdict.Stop;
        switch (verdict)
        {
            case DiademSafety.Verdict.Stop:
                DebugLog.Write(DiademRun.Key, $"[!] gathering stopped: inside {DiademAccess.Inside}, scene or load {busy ?? "none"}"
                    + (waitingSince is { } since ? $" for {(now - since).TotalSeconds:0} s" : ""));
                waitingSince = null;
                SafetyStop = true;
                Failure ??= L("Diadem gathering stopped when the duty or character changed.");
                Stop(now: true);
                return;
            case DiademSafety.Verdict.Wait:
                if (waitingSince == null) DebugLog.Write(DiademRun.Key, $"waiting for {busy} to end");
                waitingSince ??= now;
                lastWait = now;
                Status = L("Waiting for the scene to end");
                return;
        }
        waitingSince = null;
        if (releasing) { TickRelease(); return; }
        if (now - started >= TimeSpan.FromMinutes(180)) { Fail(L("The time for this Diadem visit is up.")); return; }
        var count = GameState.BagCount(goal.ItemId);
        if ((long)count - startingCount >= amount) { Status = L($"Gathered {amount} {goal.Name}"); Stop(); return; }
        if (count > lastCount) { lastCount = count; noProgressBy = now.AddMinutes(30); }
        if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots)
        {
            Status = L("Finished gathering at the free-slot limit in Settings.");
            Stop();
            return;
        }
        // A failed cast can use the last bait. Let the rod wind down and inspect the complete catches.
        if (forScore && goal.Job == FishAccess.Fisher && rod?.HandlingCatch != true && GameState.BagCount(goal.Bait) == 0)
        {
            if (count > startingCount) Stop();
            else
            {
                Unavailable = true;
                Fail(L($"Bring {core.Plans.Catalog?.ItemName(goal.Bait)} to catch {goal.Name}."));
            }
            return;
        }
        var weather = CurrentWeather();
        if (forScore && goal.Weather != 0 && (cloudedDepleted || weather != goal.Weather))
        {
            // Return a complete set or let the score planner choose an ordinary target immediately.
            Stop();
            return;
        }
        if (goal.Weather != 0 && weather != goal.Weather)
        {
            if (cloudedDepleted) { cloudedDepleted = false; route = null; }
            noProgressBy = now.AddMinutes(30);
            Status = L($"Waiting for {weatherName}");
            BeginRelease();
            return;
        }
        if (cloudedDepleted) { Status = L($"Waiting for the next {weatherName}"); return; }
        if (now >= noProgressBy) { Fail(L($"No {goal.Name} was gathered in 30 minutes.")); return; }
        if (core.Plans.Catalog is not { } catalog) { Fail(L("The game catalogue is unavailable.")); return; }
        if (goal.Job == FishAccess.Fisher) Fish(goal, catalog.Gather, weather);
        else Gather(goal, catalog.Part<DiademResources>(), now);
    }

    public void ObserveNode()
    {
        // Once the quota is met, departure holds the interaction. A window that closes during
        // a scene must not lend its confirmation to the next window, even at the same node.
        if (departure != null) { TickDeparture(observeOnly: true); return; }
        land?.ObserveNode();
        if (land is { OwnsNode: true, NodeWindowOpen: true }) sawNode = true;
    }

    private void Gather(DiademTarget goal, DiademResources data, DateTime now)
    {
        if (Scene.Busy) { ObserveNode(); return; }
        if (now < augerSettled) return;
        if (relic != null && !relic.CanGather(Services.ClientState.TerritoryType, GameState.CurrentJob,
            QuestSteps.Accepted(SkysteelRoute.Quest) ? QuestSteps.AcceptJob(SkysteelRoute.Quest) : 0, GameState.Wearing(relic.Tool)))
        {
            SafetyStop = true;
            Fail(L("Check the active Skysteel quest, your gathering class and the equipped Skysung tool."));
            return;
        }
        route ??= new DiademNodes(data.Unconfirmed, relic);
        if (land != null && pick != null)
        {
            if (land.OwnsNode && land.NodeWindowOpen) sawNode = true;
            if (sawNode && !land.NodeWindowOpen)
            {
                if (GameState.BagCount(pick.Item) > nodeStart)
                {
                    route.Harvested(pick.Node.Point);
                    if (pick.Node.Weather != 0) cloudedDepleted = true;
                    searches = 0;
                }
                else route.Missed(pick.Node.Point);
                land.Stop();
                land = null;
                pick = null;
                augerUsed = false;
                return;
            }
            // On the way, the nodes coming into view can rule the pick out (a guessed step, or the path moved on) or show
            // the material itself: turn there now instead of landing at an empty spot.
            // Beside the pick the gatherer may be waiting to open it (GP, a landing): leave that to it.
            var at = Services.Objects.LocalPlayer!.Position;
            if (!sawNode && !land.OwnsNode && !land.OpeningNode && !land.NodeWindowOpen && now >= recheckAt
                && Vector3.Distance(at, pick.Position) > 15)
            {
                recheckAt = now.AddSeconds(0.5);
                var better = route.Recheck(pick, data.Nodes, goal, GameState.JobLevel(goal.Job), goal.Weather, at, Visible(at));
                if (!ReferenceEquals(better, pick))
                {
                    DebugLog.Write(DiademRun.Key, $"node {pick.Node.Point} (rank {pick.Rank}) dropped on the way: "
                        + (better == null ? "the nodes in view rule it out" : $"node {better.Node.Point} (rank {better.Rank}) is better now"));
                    land.Stop();
                    land = null;
                    pick = null;
                    return;
                }
            }
            land.Tick();
            Status = pick.Item == goal.ItemId ? land.Status : L($"Advancing to the next node · {land.Status}");
            if (land.NeedsReview) { SafetyStop = true; Fail(land.Failure ?? GatheringDeparture.ManualClose); return; }
            if (land.Failure != null || now >= nodeBy || land.WaitingToRetry)
            {
                route.Missed(pick.Node.Point);
                BeginRelease();
            }
            return;
        }
        if (relic == null && core.Config.Diadem.UseAuger && !augerUsed && DiademAuger.TryUse(goal, core.Config.Security.MinFreeSlots))
        {
            augerUsed = true;
            augerSettled = now.AddSeconds(5);
            Status = L($"Using the Aetheromatic Auger for {goal.Name}");
            return;
        }
        // A trip that starts in a fight on foot can't mount to fly and would fail at the node: wait briefly for it to end.
        if (Services.Condition[ConditionFlag.InCombat] && !Services.Condition[ConditionFlag.Mounted])
        {
            fightSince ??= now;
            if (now - fightSince < TimeSpan.FromSeconds(20)) { Status = L("Waiting for the fight to end"); return; }
        }
        else fightSince = null;
        var me = Services.Objects.LocalPlayer!.Position;
        pick = route.Choose(data.Nodes, goal, GameState.JobLevel(goal.Job), goal.Weather, me, Visible(me));
        if (pick == null)
        {
            if (forScore && goal.Weather != 0) { cloudedDepleted = true; Stop(); return; }
            if (++searches > 1) { Unavailable = true; Fail(L($"Could not find an available node for {goal.Name}.")); return; }
            route = null;
            return;
        }
        DebugLog.Write(DiademRun.Key, $"node {pick.Node.Point} for item {pick.Item}: rank {pick.Rank}, "
            + $"{(pick.Visible ? "in view" : pick.Guess ? "step guessed" : "step known")}, {Vector3.Distance(me, pick.Position):0} yalms");
        sawNode = false;
        recheckAt = now.AddSeconds(0.5);
        fightSince = null;
        nodeStart = GameState.BagCount(pick.Item);
        nodeBy = now.AddMinutes(2);
        var area = new GatherArea(DiademAccess.Territory, pick.Position, 0, pick.Node.Base, goal.Job, pick.Node.Point);
        var visit = new GatherVisit(pick.Node.Base, DiademAccess.Territory, pick.Position, false, null);
        land = new Gatherer(core, Log, automaticReduction: false) { ProtectManualNodes = true };
        land.Begin([new GatherTarget(pick.Item, Supply.Gather, 1, 1)], _ => 1, () => NoReductions,
            gatherAreas: new Dictionary<uint, GatherArea> { [pick.Item] = area }, visit: visit);
        Status = L($"Looking for the {goal.Name} node");
    }

    // The nearest targetable object of each gathering point in the object table.
    private static Dictionary<uint, Vector3> Visible(Vector3 me)
        => Services.Objects.Where(o => o.ObjectKind == ObjectKind.GatheringPoint && o.IsTargetable)
            .GroupBy(o => o.BaseId).ToDictionary(g => g.Key, g => g.MinBy(o => Vector3.DistanceSquared(o.Position, me))!.Position);

    private void Fish(DiademTarget goal, GatherData data, uint weather)
    {
        if (rod == null)
        {
            // The plugin guard has had a frame to pause AutoHook. Refuse before putting out a rod.
            if (forScore && SkywardPlan.AutoHookProblem(OtherPlugins.State, OtherPlugins.Paused, beforeCast: true) is { } blocker)
            { Unavailable = true; Fail(blocker); return; }
            if (data.Fish(goal.ItemId) is not { } fish || GameState.BagCount(goal.Bait) == 0)
            { Unavailable = true; Fail(L($"Bring {core.Plans.Catalog!.ItemName(goal.Bait)} to catch {goal.Name}.")); return; }
            var at = Services.Objects.LocalPlayer!.Position;
            var hole = fish.Spots.Select(data.Spot).OfType<FishingSpotInfo>()
                .Where(h => h.TerritoryId == DiademAccess.Territory && h.Level <= GameState.JobLevel(goal.Job) && data.StandsFor(h.Id).Count > 0)
                .MinBy(h => data.StandsFor(h.Id).Min(s => Vector3.DistanceSquared(at, new(s.X, s.Y, s.Z))));
            if (hole == null) { Unavailable = true; Fail(L($"No fishing hole is available for {goal.Name}.")); return; }
            rod = new Fisher(core, Log, () => 0, core.Angler, allowBaitSubstitution: false, automaticReduction: false)
                { ProtectManualGear = true, DutyGround = (hole, weather) };
            rod.Begin([new GatherTarget(goal.ItemId, Supply.Fish, amount, 1)],
                _ => Math.Max(0, amount - Math.Max(0, GameState.BagCount(goal.ItemId) - startingCount)),
                () => NoReductions, (_, _) => { }, allowUpkeep: false);
        }
        if (Scene.Busy && !rod.HandlingCatch) return;
        rod.Tick();
        Status = rod.Status;
        if (rod.Failure != null && (rod.ManualGear || DiademWindows.AnyDialogue)) SafetyStop = true;
        if (forScore && rod.Unreachable.Contains(goal.ItemId))
        {
            Unavailable = true;
            Fail(rod.Failure ?? L($"Can't obtain {goal.Name}."));
        }
        else if (rod.Failure is { } why) Fail(why);
    }

    public void Stop(bool now = false)
    {
        if (target == null) return;
        stopping = true;
        if (!now && Safe()) { BeginRelease(); return; }
        land?.Stop();
        rod?.Stop(now: true);
        FinishRelease();
    }

    private void BeginRelease()
    {
        if (releasing) return;
        if (land != null) { departure = land.StopAtNode(DateTimeOffset.UtcNow); land = null; }
        rod?.Stop();
        releasing = departure != null || rod is { Idle: false } || DateTime.UtcNow < augerSettled;
        if (!releasing) FinishRelease();
    }

    private void TickRelease()
    {
        if (DateTime.UtcNow < augerSettled || !TickDeparture(observeOnly: false)) return;
        if (rod is { Idle: false }) { rod.Tick(); return; }
        FinishRelease();
    }

    private bool TickDeparture(bool observeOnly)
    {
        if (departure == null) return true;
        var action = Gatherer.LeaveNode(departure, DateTimeOffset.UtcNow, observeOnly);
        if (action == LeaveGathering.NeedsReview) { SafetyStop = true; Failure = GatheringDeparture.ManualClose; stopping = true; }
        if (action is not (LeaveGathering.Done or LeaveGathering.NeedsReview)) return false;
        departure = null;
        return true;
    }

    private void FinishRelease()
    {
        rod?.Dispose();
        rod = null;
        land = null;
        pick = null;
        departure = null;
        releasing = false;
        if (stopping) target = null;
    }

    internal static unsafe uint CurrentWeather()
    {
        var manager = WeatherManager.Instance();
        return manager == null ? 0u : manager->GetCurrentWeather();
    }

    internal bool CanChangeTool => !Finished && !releasing && Safe();

    private static string? BusyFlag()
    {
        var c = Services.Condition;
        foreach (var flag in (ReadOnlySpan<ConditionFlag>)[ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51,
            ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78])
            if (c[flag]) return flag.ToString();
        return null;
    }

    private static bool Safe()
    {
        if (!Services.Framework.IsInFrameworkUpdateThread || !DiademAccess.Inside || Services.Objects.LocalPlayer is not { IsDead: false }) return false;
        var c = Services.Condition;
        return !c[ConditionFlag.BetweenAreas] && !c[ConditionFlag.BetweenAreas51] && !c[ConditionFlag.LoggingOut]
            && !c[ConditionFlag.OccupiedInCutSceneEvent] && !c[ConditionFlag.WatchingCutscene] && !c[ConditionFlag.WatchingCutscene78];
    }

    private void FailStart(string reason) => Status = Failure = reason;
    private void Fail(string reason) { FailStart(reason); Stop(); }
    private static void Log(string message, bool problem)
    {
        if (problem) Services.Log.Warning("Diadem: {Message}", message);
        else Services.Log.Information("Diadem: {Message}", message);
        DebugLog.Write(DiademRun.Key, (problem ? "[!] " : "") + message);
    }
}
