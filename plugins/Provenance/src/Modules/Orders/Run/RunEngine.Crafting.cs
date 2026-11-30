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
                : new CraftJob(l.Recipe!, l.Crafts, !scripPhase && l.Hq, !scripPhase && l.IsTarget ? plans.QualityFor(l.Recipe!.RecipeId) : null)).ToList();
    }

    /// <summary>Everything gathered: craft whatever is left (or all of it when nothing was gathered).</summary>
    private void StartCrafting()
    {
        // To a crafting place first, when there's something to craft (the Places page's rules pick it). Without one,
        // never out in the field where monsters attack: to the nearest aetheryte of the zone first.
        if (!placeTried && CraftingLeft())
        {
            placeTried = true;
            var (at, place) = PlaceChooser.ForCrafting(core, cosmic: false, skip: placesFailed);
            if (at == CraftAt.Place && place != null && Home.BeginSpot(place, p => p.CraftHere))
            {
                Stage = RunStage.ToPlace;
                toPlace = place;
                toPlaceWhat = PlaceWords.Describe(place);
                Headline = "Going to the crafting place";
                Add($"Going to craft at {toPlaceWhat}.", false);
                return;
            }
            if (at == CraftAt.Aetheryte && place != null && !SafeHere() && Home.BeginSpot(place))
            {
                Stage = RunStage.ToPlace;
                toPlace = place;
                toPlaceWhat = place.Zone;
                Headline = "Going to craft at " + place.Zone;
                Add($"No crafting place in {PlaceWords.ZoneName(place.Territory)}: going to {place.Zone} to craft, away from monsters.", false);
                return;
            }
        }
        if (hosted && CraftingLeft() && !SafeHere())
        {
            Stop("Could not reach a safe crafting place.", problem: true, now: true);
            return;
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
    private void TickToPlace()
    {
        Detail = Home.Status;
        if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? "Stopped.", pendingStopProblem, now: true); return; }
        if (!Home.Finished) return;
        if (Home.Dropped)
        {
            // Removed or unticked on the Places page on the way: the rules choose again.
            Add($"{Capital(toPlaceWhat)} is no longer a crafting place; choosing again.", false);
            placeTried = false;
            StartCrafting();
            return;
        }
        if (Home.Failure is { } why)
        {
            if (toPlace is { Id: not 0 } failed)
            {
                // Left out from now on, and the rules choose again without it.
                Add($"Couldn't get to {toPlaceWhat}: {why} Choosing again.", true);
                NoteFailed(failed.Id, toPlaceWhat);
                placeTried = false;
            }
            else if (hosted && !SafeHere()) { Stop($"Could not reach {toPlaceWhat}: {why}", true, now: true); return; }
            else Add($"Couldn't get to {toPlaceWhat}: {why} Crafting here instead.", true);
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
        if (toPlace == null || !PlaceChooser.StillWanted(core, toPlace, p => p.CraftHere))
        {
            placeTried = false;
            StartCrafting();
            return;
        }
        if (!Home.BeginSpot(toPlace, p => p.CraftHere)) StartCrafting();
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
