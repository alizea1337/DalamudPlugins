using System.Collections.Generic;
using System.Linq;
using ECommons;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Workers;

namespace Provenance.Modules.Orders.Run;

// The order run: the crafting stage.
internal sealed partial class RunEngine
{
    /// <summary>
    /// Recipes to craft; what the plan makes in high quality (ordered items marked HQ and the crafted materials
    /// below them) gets a quality rotation, everything else the fastest.
    /// </summary>
    private List<CraftJob> CraftJobs()
    {
        var catalog = core.Plans.Catalog!;
        return ActivePlan.CraftSteps.Where(l => l.Recipe != null && l.Crafts > 0)
            .Select(l => scripPhase && l.IsTarget && catalog.Collectable(l.ItemId) is { } c
                // Collectables: quality for the top collectability (collectability is quality / 10).
                ? new CraftJob(l.Recipe!, l.Crafts, false, c.HighCollectability * 10)
                : new CraftJob(l.Recipe!, l.Crafts, !scripPhase && l.Hq)).ToList();
    }

    /// <summary>Everything gathered: craft whatever is left (or all of it when nothing was gathered).</summary>
    private void StartCrafting()
    {
        // To a crafting place first, when there's something to craft (the Places page's rules pick it). Without one,
        // never out in the field where monsters attack: to the nearest aetheryte of the zone first.
        if (!spotTried && CraftingLeft())
        {
            spotTried = true;
            var (at, place) = PlaceTrips.ForCrafting(core, cosmic: false);
            if (at == CraftAt.Place && place != null && Home.BeginSpot(place))
            {
                Stage = RunStage.ToSpot;
                toSpot = place;
                toSpotWhat = PlaceTrips.Describe(place);
                Headline = "Going to the crafting place";
                Add($"Going to craft at {toSpotWhat}.", false);
                return;
            }
            if (at == CraftAt.Aetheryte && place != null && !SafeHere() && Home.BeginSpot(place))
            {
                Stage = RunStage.ToSpot;
                toSpot = place;
                toSpotWhat = place.Zone;
                Headline = "Going to craft at " + place.Zone;
                Add($"No crafting place in {PlaceTrips.ZoneName(place.Territory)}: going to {place.Zone} to craft, away from monsters.", false);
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
            Crafter.Begin(jobs);
            craftQueueBuilt = true;
            Add($"Crafting {jobs.Sum(j => j.Crafts)} items across {jobs.Count} {(jobs.Count == 1 ? "recipe" : "recipes")}.", false);
        }
        else if (Crafter.Finished || Crafter.CraftsTotal == 0)
        {
            // Everything was already crafted between timed nodes (or the order had nothing to craft).
            if (Crafter.Failure is { } failure) Stop(failure, true, now: true);
            else Finish();
            return;
        }
        else Add("Crafting what's left.", false);
        Crafter.FinalPass();
        if (Phase == RunPhase.Pausing) Crafter.RequestPause();
        Headline = "Crafting";
    }

    /// <summary>Crafts still to do: the queue's rest once it's built, else whether the plan has any.</summary>
    private bool CraftingLeft() => craftQueueBuilt ? Crafter.CraftsDone < Crafter.CraftsTotal : CraftJobs().Count > 0;

    /// <summary>On the way to the crafting place: once there (or once it turned out it can't get there), craft.</summary>
    private void TickToSpot()
    {
        Detail = Home.Status;
        if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? "Stopped.", pendingStopProblem, now: true); return; }
        if (!Home.Finished) return;
        if (Home.Failure is { } why) Add($"Couldn't get to {toSpotWhat}: {why} Crafting here instead.", true);
        StartCrafting();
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
            if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? "Stopped.", pendingStopProblem, now: true); return; }
            if (Phase == RunPhase.Pausing)
            {
                Phase = RunPhase.Paused;
                Headline = "Paused";
                Detail = "Resume to carry on crafting.";
                Add("Paused.", false);
            }
        }
    }

    /// <summary>Remembers gathered materials a craft used, so they still count as gathered.</summary>
    private void OnCrafted(RecipeInfo recipe)
    {
        if (Stage != RunStage.Gather) return;
        foreach (var ing in recipe.Ingredients)
            if (Targets.Any(t => t.ItemId == ing.ItemId))
                consumed[ing.ItemId] = consumed.GetValueOrDefault(ing.ItemId) + ing.Amount;
    }
}
