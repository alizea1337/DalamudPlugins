using System.Collections.Generic;
using System.Linq;
using ECommons;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Workers;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: the crafting stage.
internal sealed partial class RunEngine
{
    // Freeze before crafting. Recomputing on every synthesis would reserve newly made parts as well.
    private void BeginCrafts(List<CraftJob> jobs, bool betweenWindows = false)
    {
        var reservedHq = new Dictionary<uint, int>();
        if (!scripPhase)
        {
            Dictionary<uint, int>? saddlebag = null;
            foreach (var id in jobs.SelectMany(j => j.Recipe.Ingredients).Select(i => i.ItemId).Distinct())
            {
                if (ActivePlan[id] is not { HqTarget: > 0 } line) continue;
                if (core.Config.Stock.Saddlebag) saddlebag ??= Stock.SaddlebagHq();
                reservedHq[id] = line.HqToKeepInBags(GameState.BagCount(id, true), (saddlebag?.GetValueOrDefault(id) ?? 0) + plans.InArmoury(id, hq: true));
            }
        }
        Crafter.Begin(jobs, betweenWindows, reservedHq.Count > 0 ? reservedHq : null);
    }

    /// <summary>
    /// Recipes to craft; what the plan makes in high quality (ordered items marked HQ and the crafted materials
    /// below them) gets a quality rotation, everything else the fastest.
    /// </summary>
    private List<CraftJob> CraftJobs()
    {
        var catalog = core.Plans.Catalog!;
        var jobs = new List<CraftJob>();
        foreach (var line in ActivePlan.CraftSteps)
        {
            if (line.Recipe is not { } recipe || line.Crafts <= 0) continue;
            if (scripPhase && line.IsTarget && catalog.Collectable(line.ItemId) is { } c)
            {
                // Aim for the top tier but accept any item the appraiser can take.
                jobs.Add(new CraftJob(recipe, line.Crafts, false, c.HighCollectability * 10));
                continue;
            }

            // A recipe can also supply parts, ordinary lines and spare units from a multi-item yield.
            var strict = scripPhase ? 0 : line.RequiredHqCrafts;
            if (strict > 0) jobs.Add(new CraftJob(recipe, strict, true, RequireHq: true));
            if (line.Crafts > strict)
                jobs.Add(new CraftJob(recipe, line.Crafts - strict, !scripPhase && line.Hq,
                    !scripPhase && line.IsTarget ? plans.QualityFor(recipe.RecipeId) : null));
        }
        return jobs;
    }

    /// <summary>Everything gathered: craft whatever is left (or all of it when nothing was gathered).</summary>
    private void StartCrafting()
    {
        orderSpace.End();
        // To a crafting place first, when there's something to craft (the Places page's rules pick it). Without one,
        // never out in the field where monsters attack: to the nearest aetheryte of the zone first.
        if (!placeTried && CraftingLeft())
        {
            placeTried = true;
            var (at, place) = CraftingPlace();
            if (at == CraftAt.Place && place != null && BeginCraftingTrip(place))
            {
                Stage = RunStage.ToPlace;
                toPlace = place;
                toPlaceWhat = PlaceWords.Describe(place);
                Headline = L("Going to the crafting place");
                Add(L($"Going to craft at {toPlaceWhat}."), false);
                return;
            }
            if (at == CraftAt.Aetheryte && place != null && !SafeHere() && Home.BeginSpot(place))
            {
                Stage = RunStage.ToPlace;
                toPlace = place;
                toPlaceWhat = place.Zone;
                Headline = L($"Going to craft at {place.Zone}");
                Add(L($"No crafting place in {PlaceWords.ZoneName(place.Territory)}: going to {place.Zone} to craft, away from monsters."), false);
                return;
            }
        }
        if (hosted && CraftingLeft())
        {
            var check = CheckHere(starting: true);
            if (check == CraftPlaceAction.Wait)
            {
                Stage = RunStage.CheckPlace;
                Headline = L("Checking the ground around the saved spot");
                Detail = "";
                return;
            }
            if (check == CraftPlaceAction.Hold)
            {
                if (logCraftPlace != null) HoldForCraftPlace();
                else Stop(L("Could not reach a safe crafting place."), problem: true, now: true);
                return;
            }
        }
        Stage = RunStage.Craft;
        craftingBetween = false;
        yielding = false;
        if (!craftQueueBuilt)
        {
            var jobs = CraftJobs();
            if (jobs.Count == 0) { Finish(); return; }
            BeginCrafts(jobs);
            craftQueueBuilt = true;
            var craftItems = jobs.Sum(j => j.Crafts);
            Add(jobs.Count == 1 ? L($"Crafting {craftItems} items across {jobs.Count} recipe.") : L($"Crafting {craftItems} items across {jobs.Count} recipes."), false);
        }
        else if (Crafter.Finished || Crafter.CraftsTotal == 0)
        {
            // Everything was already crafted between timed nodes (or the order had nothing to craft).
            if (Crafter.Failure is { } failure) Stop(failure, true, now: true);
            else Finish();
            return;
        }
        else Add(L("Crafting what's left."), false);
        Crafter.FinalPass();
        if (Phase == RunPhase.Pausing) Crafter.RequestPause();
        Headline = L("Crafting");
    }

    /// <summary>Crafts still to do: the queue's rest once it's built, else whether the plan has any.</summary>
    private bool CraftingLeft() => craftQueueBuilt ? Crafter.CraftsDone < Crafter.CraftsTotal : CraftJobs().Count > 0;

    /// <summary>On the way to the crafting place: once there (or once it turned out it can't get there), craft.</summary>
    private void TickToPlace()
    {
        Detail = Home.Status;
        if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? L("Stopped."), pendingStopProblem, now: true); return; }
        if (!Home.Finished) return;
        // Paused because another plugin moved the character: nothing against the place, and Resume sets off for it again.
        if (Phase == RunPhase.Pausing && Home.SteeredAway) { PauseErrand(); return; }
        if (logCraftPlace != null)
        {
            var check = CheckArrival();
            if (check == CraftPlaceAction.Wait) return;
            if (check == CraftPlaceAction.Hold) { HoldForCraftPlace(Home.Failure, afterTrip: true); return; }
        }
        if (Home.Dropped)
        {
            // Removed or unticked on the Places page on the way: the rules choose again.
            Add(L($"{Capital(toPlaceWhat)} is no longer a crafting place; choosing again."), false);
            placeTried = false;
            StartCrafting();
            return;
        }
        if (Home.Failure is { } why)
        {
            if (toPlace is { Id: not 0 } failed)
            {
                // Left out from now on, and the rules choose again without it.
                Add(L($"Couldn't get to {toPlaceWhat}: {why} Choosing again."), true);
                NoteFailed(failed.Id, toPlaceWhat);
                placeTried = false;
            }
            else if (hosted && !SafeHere()) { Stop(L($"Could not reach {toPlaceWhat}: {why}"), true, now: true); return; }
            else Add(L($"Couldn't get to {toPlaceWhat}: {why} Crafting here instead."), true);
        }
        StartCrafting();
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>
    /// Back from a knock-out or a duty on the way to a crafting place: the same place again while it's still in the list
    /// and ticked (looked up again), otherwise the rules choose again.
    /// </summary>
    private void ResumeTripToPlace()
    {
        if (logCraftPlace != null && LogDestination == null) { HoldForCraftPlace(); return; }
        if (toPlace == null || !PlaceChooser.StillWanted(core, toPlace, p => p.CraftHere))
        {
            placeTried = false;
            StartCrafting();
            return;
        }
        if (!BeginCraftingTrip(toPlace)) StartCrafting();
    }

    private void TickCrafting()
    {
        Detail = Crafter.Status;
        if (Crafter.Finished)
        {
            if (Crafter.Failure is { } failure) Stop(failure, true, now: true);
            else if (pendingStop != null) Stop(pendingStop, pendingStopProblem, now: true);
            else Finish();
            return;
        }
        if (Crafter.IsPaused)
        {
            if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? L("Stopped."), pendingStopProblem, now: true); return; }
            if (Phase == RunPhase.Pausing)
            {
                Phase = RunPhase.Paused;
                Headline = L("Paused");
                Detail = L("Resume to carry on crafting.");
                Add(L("Paused."), false);
            }
        }
    }

    /// <summary>All confirmed log crafts count. Only crafts during gathering can spend an active gather target.</summary>
    private void OnCrafted(RecipeInfo recipe)
    {
        if (Stage == RunStage.Gather) gathered.Crafted(recipe, Targets);
        plans.LogStock?.Crafted(recipe, forScrips: scripPhase);
        if (Stage == RunStage.Gather && orderSpace.Confirmed(recipe) && Phase != RunPhase.Stopping)
        {
            yielding = true;
            Crafter.RequestYield();
        }
    }
}
