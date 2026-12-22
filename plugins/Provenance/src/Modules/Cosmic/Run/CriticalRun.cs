using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Workers;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>One of a red alert's requested missions, from the Critical tab to its own collection point.</summary>
internal sealed class CriticalRun(CoreContext core, Crafter crafter, CosmicGatherer gatherer)
{
    private enum Step { Idle, Equip, Board, Accept, Work, Craft, Gather, ToPoint, HandIn, Receipt, Recover, Done }
    private readonly Travel travel = new();
    private readonly HashSet<(long Ends, uint Mission)> deferred = [];
    private Step step;
    private CriticalAlert? chosen;
    private DateTime deadline, next, receivedBy;
    private long runUntil, requestedAt, lastRequest, lastAlert, checkAlert;
    private ulong requester;
    private ulong character;
    private bool alertEnded;
    private CriticalIdentity? owned, working;
    private CriticalRecovery? recovery;
    private string recoveryReason = "";
    private ulong box;
    private int attempts;
    private CriticalReward before;
    private bool readyMessage, askedReport, taken;

    public CosmicMission? Mission { get; private set; }
    public bool Done => step == Step.Done;
    public bool Crafting => step == Step.Craft;
    /// <summary>Why the mission failed, while the run waits for the game to clear it; null otherwise.</summary>
    public string? Recovering => step == Step.Recover ? recoveryReason : null;
    public bool Completed { get; private set; }
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    private bool Enabled => core.Config.Cosmic.Has(CosmicExtra.RedAlerts) && core.Config.Cosmic.Has(CosmicExtra.CriticalMissions);

    public void ResetSession() => deferred.Clear();

    public bool TryStart(CosmicData data, IReadOnlyCollection<uint> classes, CosmicMission? existing = null)
    {
        if (!Enabled || !CriticalAlert.Ready) return false;
        var frame = CriticalAlert.Read();
        var now = GameState.ServerTime();
        deferred.RemoveWhere(x => x.Ends < now);
        CosmicMission? mission;
        if (existing != null)
        {
            if (Game.Cosmic.ActiveMission != existing.Id || Game.Cosmic.CurrentPlanet != existing.Planet ||
                !classes.Contains(existing.ClassJob) || !WorkKnown(existing)) return false;
            mission = existing;
        }
        else
        {
            if (frame == null) return false;
            mission = frame.Missions.Select(data.Mission).OfType<CosmicMission>()
                .Where(m => m.Planet == Game.Cosmic.CurrentPlanet && classes.Contains(m.ClassJob) &&
                    frame.Demand.CanStart(Game.Cosmic.ActiveMission, m.ClassJob, now) && WorkKnown(m) &&
                    !deferred.Contains((frame.Demand.Ends, m.Id)) && GameState.JobLevel(m.ClassJob) >= 10 &&
                    (GameState.CurrentJob == m.ClassJob || GameState.BestGearset(m.ClassJob) >= 0))
                .OrderBy(m => m.ClassJob == GameState.CurrentJob ? 0 : 1).ThenBy(m => m.Id).FirstOrDefault();
        }
        if (mission == null) return false;
        Mission = mission;
        chosen = frame?.Missions.Contains(mission.Id) == true ? frame : null;
        taken = existing != null;
        Completed = readyMessage = askedReport = false;
        lastAlert = now;
        checkAlert = now + 3;
        alertEnded = false;
        owned = working = null;
        recovery = null;
        requestedAt = lastRequest = 0;
        requester = 0;
        character = Services.PlayerState.ContentId;
        box = 0;
        Failure = null;
        attempts = 0;
        next = receivedBy = default;
        runUntil = taken ? MissionEnds(mission, now) : frame!.Demand.Ends;
        Move(Step.Equip, L($"Red alert · {mission.Name}"), 18);
        return true;
    }

    private static long MissionEnds(CosmicMission m, long now) =>
        now + (long)Math.Ceiling(Game.Cosmic.SecondsLeft(m, null, false).Seconds ?? m.TimeLimitSeconds);

    private bool WorkKnown(CosmicMission m)
    {
        if (CriticalAlert.Destination(m) == null || m.Objective is not { } work || m.SecondClassJob != 0 || m.TimeLimitSeconds <= 0) return false;
        if (work.Text == 140 && m.IsCraft)
            return m.Final is { } craft && CriticalRecipe.Supported(m.Steps.Count, craft.ItemId, work.ScoredItems, work.Bronze) &&
                (core.Plans.Catalog?.CosmicRecipe(craft.RecipeId) ?? core.Plans.Catalog?.Recipe(craft.RecipeId)) != null;
        if (m.Targets is not [{ Count: > 0 } target] || m.Marker == null) return false;
        if (m.ClassJob is 16 or 17) return work.Text == 139;
        return m.ClassJob == 18 && work.Text == 141 && core.Plans.Catalog?.Gather.Fish(target.ItemId) is { Spear: false } &&
            CosmicRoutes.Table.FishingAt(m.MapMarker)?.Territory == m.Planet.Territory();
    }

    public void Tick()
    {
        if (step is Step.Idle or Step.Done || Mission is not { } m) return;
        var ready = CriticalAlert.Ready;
        var now = ready ? GameState.ServerTime() : 0;
        var active = ready ? Game.Cosmic.ActiveMission : 0;
        if (ready && (Services.PlayerState.ContentId != character || Game.Cosmic.CurrentPlanet != m.Planet))
        { StopForPlayer(L("The character or planet changed during the red alert.")); return; }
        var progress = CriticalRecovery.Progress(ready, m.Id, active, step == Step.Receipt);
        if (progress == CriticalProgress.Foreign)
        { StopForPlayer(L("A different mission is under way. It is still with the player.")); return; }
        if (ready && !taken && active != 0)
        {
            if (active != m.Id || step != Step.Accept || attempts == 0)
            { StopForPlayer(L("A mission was started by hand before this run could take it.")); return; }
            taken = true;
            runUntil = now + m.TimeLimitSeconds;
            Game.Cosmic.CloseBoard();
            Move(Step.Work, L($"Working on {m.Name}"), 45);
        }
        if (taken && progress == CriticalProgress.Work && step != Step.Equip && GameState.CurrentJob != m.ClassJob)
        { StopForPlayer(L("The class changed during the critical mission.")); return; }
        if (taken && progress == CriticalProgress.Work && CriticalAlert.Identity(m) is { } live)
        {
            if (working != null && working != live)
            { StopForPlayer(L("The active registration changed. Check the current mission before continuing.")); return; }
            if (requestedAt == 0) working ??= live;
            else if (owned == null && live.FromRequest(requester, requestedAt, lastRequest, m.TimeLimitSeconds))
            {
                working = owned = live;
                recovery?.Claim(live);
                runUntil = live.Ends;
            }
        }
        if (step == Step.Recover) { Recover(m, ready, active); return; }
        if (taken && progress == CriticalProgress.Ended)
        { Defer(L("The critical mission ended before delivery. Continuing with the next mission.")); return; }
        if (DateTime.UtcNow >= deadline || now >= runUntil && step != Step.Receipt)
        {
            if (!taken) { Defer(L("The critical mission is no longer available.")); return; }
            Fail(L($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}."));
            return;
        }
        if (!ready) return;
        if (taken && progress == CriticalProgress.CheckDelivery)
        {
            // The game can clear the active mission before the collection point has finished speaking.
            if (!readyMessage && Interact.IsOpen("Talk") && DateTime.UtcNow >= next)
            {
                next = DateTime.UtcNow.AddMilliseconds(350);
                Verify(m);
                if (Done) return;
            }
            if (before.Confirmed(active, readyMessage, Reward(m)))
            {
                Completed = true;
                End(L($"Delivered {m.Name}"));
            }
            else if (receivedBy == default) receivedBy = DateTime.UtcNow.AddSeconds(6);
            else if (DateTime.UtcNow >= receivedBy) Fail(L("The mission ended, but its delivery reward could not be confirmed."));
            return;
        }
        if (DateTime.UtcNow < next) return;
        next = DateTime.UtcNow.AddMilliseconds(350);
        if (!taken && (!Enabled || !core.Config.Cosmic.Classes.Contains(m.ClassJob) || !StillEligible(m)))
        { Defer(L("The red alert no longer has a selected mission to take.")); return; }
        if (taken && checkAlert <= now && !alertEnded)
        {
            checkAlert = now + 3;
            var announcement = CriticalAlert.Read();
            if (announcement != null && announcement.Missions.Contains(m.Id) && (chosen == null ||
                announcement.EventId == chosen.EventId && announcement.Variant == chosen.Variant && announcement.Demand.Ends == chosen.Demand.Ends))
            { chosen ??= announcement; lastAlert = now; }
            else alertEnded = now - lastAlert >= 6 || chosen != null && now >= chosen.Demand.Ends;
        }
        // A ready consignment still gets its delivery attempt. New work cannot be relied on once the alert's sites go.
        if (alertEnded && step is not (Step.Receipt or Step.Craft) && !WorkReady(m))
        { Fail(L("The red alert ended before its supplies were ready.")); return; }
        switch (step)
        {
            case Step.Equip:
                if (GameState.CurrentJob == m.ClassJob)
                    Move(taken ? Step.Work : Step.Board, taken ? L($"Working on {m.Name}") : L("Opening the critical missions"), taken ? 45 : 12);
                else if (!Game.Cosmic.Busy && !Scene.Busy && GameState.BestGearset(m.ClassJob) is >= 0 and var set)
                {
                    GameState.EquipGearset(set);
                    next = DateTime.UtcNow.AddSeconds(3);
                }
                break;
            case Step.Board:
                CriticalAlert.ShowMissions();
                if (CriticalAlert.Offered(m.Id, m.ClassJob)) Move(Step.Accept, L($"Taking {m.Name}"), 12);
                else next = DateTime.UtcNow.AddSeconds(1);
                break;
            case Step.Accept:
                if (Scene.Busy || Game.Cosmic.Busy || !CriticalAlert.Offered(m.Id, m.ClassJob) || attempts >= 2) break;
                if (Game.Cosmic.Accept(m.Id))
                {
                    if (attempts == 0) { requestedAt = now; requester = Services.PlayerState.ContentId; }
                    lastRequest = now;
                    attempts++;
                }
                next = DateTime.UtcNow.AddSeconds(4);
                break;
            case Step.Work: Work(m); break;
            case Step.Craft:
                crafter.Tick();
                Status = crafter.Status;
                if (!crafter.Finished) break;
                if (crafter.Failure is { } why) { Fail(why); break; }
                Move(Step.Work, L($"Checking the score for {m.Name}"), 20);
                next = DateTime.UtcNow.AddSeconds(1);
                break;
            case Step.Gather:
                gatherer.Tick();
                Status = gatherer.Status;
                if (!gatherer.Finished) break;
                if (gatherer.Failure is { } error) { Fail(error); break; }
                if (!WorkReady(m)) { Fail(L("The Cosmopouch did not confirm the requested supplies.")); break; }
                TravelToPoint(m);
                break;
            case Step.ToPoint:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Could not reach the collection point.")); break; }
                if (travel.Current == Travel.State.Arrived) Move(Step.HandIn, L("Locating the mission’s collection point"), 20);
                break;
            case Step.HandIn: HandIn(m); break;
            case Step.Receipt: Verify(m); break;
        }
    }

    private bool StillEligible(CosmicMission m)
        => CriticalAlert.Read() is { } fresh && chosen != null && fresh.EventId == chosen.EventId && fresh.Variant == chosen.Variant &&
            fresh.Demand.Ends == chosen.Demand.Ends && fresh.Missions.Contains(m.Id) &&
            fresh.Demand.CanStart(Game.Cosmic.ActiveMission, m.ClassJob, GameState.ServerTime());

    private static bool WorkReady(CosmicMission m) => m.IsCraft ? Game.Cosmic.Score >= m.Bronze :
        m.Targets.Count == 1 && GameState.PouchCount(m.Targets[0].ItemId) >= m.Targets[0].Count;

    private void Work(CosmicMission m)
    {
        if (Game.Cosmic.ActiveMission != m.Id || GameState.CurrentJob != m.ClassJob || Scene.Busy || Game.Cosmic.Busy) return;
        if (WorkReady(m)) { TravelToPoint(m); return; }
        if (m.IsCraft)
        {
            var final = m.Final!;
            var recipe = core.Plans.Catalog?.CosmicRecipe(final.RecipeId) ?? core.Plans.Catalog?.Recipe(final.RecipeId);
            if (recipe == null || GameState.PouchCount(final.IngredientId) < final.IngredientAmount)
            { Fail(L("The Cosmopouch has insufficient supplies for the critical recipe.")); return; }
            crafter.Begin([new CraftJob(recipe, 1, true, Cosmic: true, UseConsumables: core.Config.Cosmic.EatsConsumables)]);
            Move(Step.Craft, L($"Crafting {m.Name}"), Math.Max(60, m.TimeLimitSeconds));
        }
        else
        {
            gatherer.Begin(m, m.Targets[0].ItemId, m.Targets[0].Count, character);
            Move(Step.Gather, L($"Gathering {m.Name}"), Math.Max(60, m.TimeLimitSeconds));
        }
    }

    private void TravelToPoint(CosmicMission m)
    {
        var site = CriticalAlert.Destination(m)!;
        if (Interact.IsOpen("WKSRecipeNotebook")) Interact.Close("WKSRecipeNotebook");
        travel.GoTo(L("the critical mission’s collection point"), m.Planet.Territory(), new(site.X, site.Z), 3f,
            () => CriticalAlert.CollectionPoint(site)?.Position, CriticalSites.Ground(m.Objectives![1].MapMarker, site.X, site.Z));
        Move(Step.ToPoint, L("Travelling to the mission’s collection point"), 150);
    }

    private void HandIn(CosmicMission m)
    {
        if (Scene.Busy || Game.Cosmic.Busy || Interact.IsOpen("Talk") || Interact.IsOpen("SelectYesno")) return;
        if (!WorkReady(m)) { Fail(L("The supplies for this critical mission changed before delivery.")); return; }
        var obj = CriticalAlert.CollectionPoint(CriticalAlert.Destination(m)!);
        if (obj == null) return;
        if (Interact.Distance(obj) > 5 || Interact.InReach(obj) == false) { TravelToPoint(m); return; }
        if (Interact.RefusalOnFoot(obj) is { } why) { Fail(why); return; }
        before = Reward(m);
        if (!Interact.With(obj)) return;
        box = obj.GameObjectId;
        Move(Step.Receipt, L("Checking the critical mission delivery"), 30);
    }

    private static CriticalReward Reward(CosmicMission m) => new(Game.Cosmic.Credits,
        GameState.CurrencyCount(m.Planet.CreditItem()), CosmicResearch.Score(m.ClassJob), Game.Cosmic.Golded(m.Id));

    private void Verify(CosmicMission m)
    {
        if (Interact.IsOpen("Talk"))
        {
            var line = CriticalAlert.Dialogue(box);
            if (line < 0) return;
            Interact.SkipTalk();
            if (line != 3) { Fail(L("The collection point did not accept the supplies for this mission.")); return; }
            readyMessage = true;
            return;
        }
        if (!readyMessage || askedReport || Scene.Busy) return;
        askedReport = CriticalAlert.ReportReady(m.Id);
        next = DateTime.UtcNow.AddSeconds(1);
    }

    private void Move(Step to, string status, int seconds) { step = to; Status = status; deadline = DateTime.UtcNow.AddSeconds(seconds); }
    private void Defer(string status)
    {
        if (chosen != null && Mission != null) deferred.Add((chosen.Demand.Ends, Mission.Id));
        if (step is Step.Board or Step.Accept && CriticalAlert.Ready) Game.Cosmic.CloseBoard();
        End(status);
    }
    private void End(string status) { Stop(); step = Step.Done; Status = status; }
    private void StopForPlayer(string why) { Failure = why; End(why); }
    private void Fail(string status)
    {
        if (!taken || Mission is not { } m) { Defer(status); return; }
        if (chosen != null) deferred.Add((chosen.Demand.Ends, m.Id));
        ReleaseWorkers();
        recoveryReason = status;
        // Adopted missions have no local acceptance receipt. Give the mission time to clear on its own.
        var left = Math.Clamp(runUntil - GameState.ServerTime(), 0, m.TimeLimitSeconds);
        recovery = new CriticalRecovery(m.Id, owned, DateTimeOffset.UtcNow.AddSeconds(left + 15));
        step = Step.Recover;
        Status = L($"{status} Waiting for the active mission to clear.");
    }

    private void Recover(CosmicMission m, bool ready, uint active)
    {
        if (recovery == null || DateTime.UtcNow < next) return;
        next = DateTime.UtcNow.AddMilliseconds(350);
        var now = DateTimeOffset.UtcNow;
        var identity = ready ? CriticalAlert.Identity(m) : null;
        switch (recovery.Next(now, ready, active, identity, ready && CriticalAlert.CanRelease(m)))
        {
            case CriticalRecoveryAction.Continue:
                End(recoveryReason);
                break;
            case CriticalRecoveryAction.Release:
                recovery.Sent(now);
                Game.Cosmic.Abandon(m.ClassJob is >= 16 and <= 18);
                break;
            case CriticalRecoveryAction.NeedsPlayer:
                StopForPlayer(L($"{recoveryReason} The game could not confirm the end of the mission. Check the mission window before continuing."));
                break;
        }
    }

    public void Pause()
    {
        ReleaseWorkers();
        // Keep the native acceptance and the collection receipt, including a delivery cleared while paused.
        if (step is not (Step.Accept or Step.Receipt or Step.Recover)) step = Step.Equip;
    }

    public void Resume()
    {
        next = receivedBy = default;
        deadline = DateTime.UtcNow.AddSeconds(step == Step.Receipt ? 30 : 18);
    }

    private void ReleaseWorkers()
    {
        if (step == Step.ToPoint) travel.Cancel();
        if (step == Step.HandIn) Interact.StopApproach();
        if (step == Step.Gather) gatherer.Cancel();
        if (step == Step.Craft) crafter.Release("the critical mission stopped");
    }

    public void Stop()
    {
        ReleaseWorkers();
        step = Step.Idle;
    }
}
