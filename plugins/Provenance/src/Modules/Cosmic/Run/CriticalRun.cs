using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Workers;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>One of a red alert's requested missions, from the Critical tab to its own collection point.</summary>
internal sealed class CriticalRun(CoreContext core, Crafter crafter, CosmicGatherer gatherer)
{
    private enum Step { Idle, Equip, Board, Accept, Work, Craft, Gather, ToPoint, HandIn, Receipt, Done }
    private readonly Travel travel = new();
    private readonly HashSet<(long Ends, uint Mission)> deferred = [];
    private Step step;
    private CriticalAlert? chosen;
    private DateTime deadline, next, receivedBy;
    private long runUntil;
    private ulong box;
    private int attempts;
    private CriticalReward before;
    private bool readyMessage, askedReport, taken;

    public CosmicMission? Mission { get; private set; }
    public bool Done => step == Step.Done;
    public bool Crafting => step == Step.Craft;
    public bool Completed { get; private set; }
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }

    public void ResetSession() => deferred.Clear();

    public bool TryStart(CosmicData data, IReadOnlyCollection<uint> classes, CosmicMission? existing = null)
    {
        var frame = CriticalAlert.Read();
        if (frame == null) return false;
        var now = GameState.ServerTime();
        deferred.RemoveWhere(x => x.Ends < now);
        CosmicMission? mission;
        if (existing != null)
        {
            if (Game.Cosmic.ActiveMission != existing.Id || !frame.Missions.Contains(existing.Id) || !WorkKnown(existing)) return false;
            mission = existing;
        }
        else
        {
            mission = frame.Missions.Select(data.Mission).OfType<CosmicMission>()
                .Where(m => m.Planet == Game.Cosmic.CurrentPlanet && classes.Contains(m.ClassJob) &&
                    frame.Demand.CanStart(Game.Cosmic.ActiveMission, m.ClassJob, now, WorkBudget(m)) && WorkKnown(m) &&
                    !deferred.Contains((frame.Demand.Ends, m.Id)) && GameState.JobLevel(m.ClassJob) >= 10 &&
                    (GameState.CurrentJob == m.ClassJob || GameState.BestGearset(m.ClassJob) >= 0))
                .OrderBy(m => m.ClassJob == GameState.CurrentJob ? 0 : 1).ThenBy(m => m.Id).FirstOrDefault();
        }
        if (mission == null) return false;
        Mission = mission;
        chosen = frame;
        taken = existing != null;
        Completed = readyMessage = askedReport = false;
        box = 0;
        Failure = null;
        attempts = 0;
        next = receivedBy = default;
        // The live alert and the mission both have deadlines. An accepted mission may receive a short delivery grace.
        runUntil = Math.Min(now + Math.Max(60, mission.TimeLimitSeconds), frame.Demand.Ends + 60);
        Move(Step.Equip, $"Red alert · {mission.Name}", 18);
        return true;
    }

    private static int WorkBudget(CosmicMission m) => m.IsCraft ? 100 : m.ClassJob == 18 ? 180 : 130;

    private bool WorkKnown(CosmicMission m)
    {
        if (CriticalAlert.Destination(m) == null || m.Objective is not { } work || m.SecondClassJob != 0) return false;
        if (work.Text == 140 && m.IsCraft)
            return m.Final is { } craft && work.Bronze > 0 && work.ScoredItems.Contains(craft.ItemId) &&
                (core.Plans.Catalog?.CosmicRecipe(craft.RecipeId) ?? core.Plans.Catalog?.Recipe(craft.RecipeId)) != null;
        if (m.Targets is not [{ Count: > 0 } target] || m.Marker == null) return false;
        if (m.ClassJob is 16 or 17) return work.Text == 139;
        return m.ClassJob == 18 && work.Text == 141 && core.Plans.Catalog?.Gather.Fish(target.ItemId) is { Spear: false } &&
            CosmicRoutes.Table.FishingAt(m.MapMarker)?.Territory == m.Planet.Territory();
    }

    public void Tick()
    {
        if (step is Step.Idle or Step.Done || Mission is not { } m || chosen == null) return;
        if (DateTime.UtcNow >= deadline || GameState.ServerTime() >= runUntil)
        {
            if (!taken) { Defer("The critical mission is no longer available."); return; }
            Fail($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}.");
            return;
        }
        if (!CriticalAlert.Ready) return;
        if (Game.Cosmic.CurrentPlanet != m.Planet) { Fail("The character left the red alert’s planet."); return; }
        var active = Game.Cosmic.ActiveMission;
        if (active != 0 && active != m.Id) { Fail("A different mission is under way."); return; }
        if (taken && active == 0)
        {
            if (step != Step.Receipt) { Fail("The critical mission ended before delivery was confirmed."); return; }
            if (before.Confirmed(active, readyMessage, Reward(m)))
            {
                Completed = true;
                End($"Delivered {m.Name}");
            }
            else if (receivedBy == default) receivedBy = DateTime.UtcNow.AddSeconds(6);
            else if (DateTime.UtcNow >= receivedBy) Fail("The mission ended, but its delivery reward could not be confirmed.");
            return;
        }
        if (!taken && active == 0 && (!StillEligible(m) || core.Config.Cosmic.Classes.Contains(m.ClassJob) == false))
        { Defer("The red alert no longer needs this mission."); return; }
        if (DateTime.UtcNow < next) return;
        next = DateTime.UtcNow.AddMilliseconds(350);
        switch (step)
        {
            case Step.Equip:
                if (GameState.CurrentJob == m.ClassJob)
                    Move(taken ? Step.Work : Step.Board, taken ? $"Working on {m.Name}" : "Opening the critical missions", taken ? 45 : 12);
                else if (!Game.Cosmic.Busy && !Scene.Busy && GameState.BestGearset(m.ClassJob) is >= 0 and var set)
                {
                    GameState.EquipGearset(set);
                    next = DateTime.UtcNow.AddSeconds(3);
                }
                break;
            case Step.Board:
                CriticalAlert.ShowMissions();
                if (CriticalAlert.Offered(m.Id, m.ClassJob)) Move(Step.Accept, $"Taking {m.Name}", 12);
                else next = DateTime.UtcNow.AddSeconds(1);
                break;
            case Step.Accept:
                if (active == m.Id)
                {
                    taken = true;
                    Game.Cosmic.CloseBoard();
                    Move(Step.Work, $"Working on {m.Name}", 45);
                    break;
                }
                if (Scene.Busy || Game.Cosmic.Busy || !CriticalAlert.Offered(m.Id, m.ClassJob) || attempts >= 2) break;
                if (Game.Cosmic.Accept(m.Id)) attempts++;
                next = DateTime.UtcNow.AddSeconds(4);
                break;
            case Step.Work: Work(m); break;
            case Step.Craft:
                crafter.Tick();
                Status = crafter.Status;
                if (!crafter.Finished) break;
                if (crafter.Failure is { } why) { Fail(why); break; }
                Move(Step.Work, $"Checking the score for {m.Name}", 20);
                next = DateTime.UtcNow.AddSeconds(1);
                break;
            case Step.Gather:
                gatherer.Tick();
                Status = gatherer.Status;
                if (!gatherer.Finished) break;
                if (gatherer.Failure is { } error) { Fail(error); break; }
                if (!WorkReady(m)) { Fail("The Cosmopouch did not confirm the requested supplies."); break; }
                TravelToPoint(m);
                break;
            case Step.ToPoint:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? "Could not reach the collection point."); break; }
                if (travel.Current == Travel.State.Arrived) Move(Step.HandIn, "Locating the mission’s collection point", 20);
                break;
            case Step.HandIn: HandIn(m); break;
            case Step.Receipt: Verify(m); break;
        }
    }

    private bool StillEligible(CosmicMission m)
        => CriticalAlert.Read() is { } fresh && chosen != null && fresh.EventId == chosen.EventId && fresh.Variant == chosen.Variant &&
            fresh.Demand.Ends == chosen.Demand.Ends && fresh.Missions.Contains(m.Id) && fresh.Demand.CanStart(0, m.ClassJob, GameState.ServerTime(), 60);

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
            { Fail("The Cosmopouch has insufficient supplies for the critical recipe."); return; }
            crafter.Begin([new CraftJob(recipe, 1, true, Cosmic: true, UseConsumables: core.Config.Cosmic.EatsConsumables)]);
            Move(Step.Craft, $"Crafting {m.Name}", Math.Max(60, m.TimeLimitSeconds));
        }
        else
        {
            gatherer.Begin(m, m.Targets[0].ItemId, m.Targets[0].Count);
            Move(Step.Gather, $"Gathering {m.Name}", Math.Max(60, m.TimeLimitSeconds));
        }
    }

    private void TravelToPoint(CosmicMission m)
    {
        var site = CriticalAlert.Destination(m)!;
        if (Interact.IsOpen("WKSRecipeNotebook")) Interact.Close("WKSRecipeNotebook");
        travel.GoTo("the critical mission’s collection point", m.Planet.Territory(), new(site.X, site.Z), 3f,
            () => CriticalAlert.CollectionPoint(site)?.Position);
        Move(Step.ToPoint, "Travelling to the mission’s collection point", 150);
    }

    private void HandIn(CosmicMission m)
    {
        if (Scene.Busy || Game.Cosmic.Busy || Interact.IsOpen("Talk") || Interact.IsOpen("SelectYesno")) return;
        if (!WorkReady(m)) { Fail("The supplies for this critical mission changed before delivery."); return; }
        var obj = CriticalAlert.CollectionPoint(CriticalAlert.Destination(m)!);
        if (obj == null) return;
        if (Interact.Distance(obj) > 5 || Interact.InReach(obj) == false) { TravelToPoint(m); return; }
        if (Interact.Refusal(obj) is { } why) { Fail(why); return; }
        before = Reward(m);
        if (!Interact.With(obj)) return;
        box = obj.GameObjectId;
        Move(Step.Receipt, "Checking the critical mission delivery", 30);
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
            if (line != 3) { Fail("The collection point did not accept the supplies for this mission."); return; }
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
    private void Fail(string status) { Failure = status; End(status); }
    public void Stop()
    {
        if (step == Step.ToPoint) travel.Cancel();
        if (step == Step.Gather) gatherer.Cancel();
        if (step == Step.Craft) crafter.Release("the critical mission stopped");
        step = Step.Idle;
    }
}
