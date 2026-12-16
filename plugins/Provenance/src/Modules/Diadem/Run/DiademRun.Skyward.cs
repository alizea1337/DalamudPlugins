using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Game;
using Provenance.Modules.Diadem.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Run;

internal sealed partial class DiademRun
{
    private uint[] scoreJobs = [];
    private readonly Dictionary<uint, int> confirmed = new();
    private readonly Dictionary<uint, string> skipped = new();
    private readonly HashSet<uint> refusedRecipes = [];
    private readonly SkywardWeather scoreWeather;
    private readonly SkywardStockWait stockWait = new();
    private string? lastRefusal;
    private uint scoreRecipe;
    public IReadOnlyDictionary<uint, string> Skipped => skipped;
    private bool FisherTicked => scoreJobs.Contains(FishAccess.Fisher) && !skipped.ContainsKey(FishAccess.Fisher);
    private uint scoreJob;
    private int scoreTarget;
    private DateTime solveBy, planAfter;
    private enum ScoreStep { Initial, BeforeInspection, BeforeDelivery, AfterTrade }
    private ScoreStep scoreStep;
    private SkywardCheck scoreCheck = new(default);
    private DiademOrder? ingredient;
    private bool playingCard, playCards;

    private string? PrepareSkyward(GameCatalog catalog)
    {
        scoreJobs = SkywardPlan.Classes(Settings.SkywardClasses, GameState.JobLevel);
        if (scoreJobs.Length == 0) return L("Tick at least one class at level 80 or above.");
        var tiers = catalog.Part<RestorationSupplies>().Tiers;
        scoreTarget = Settings.SkywardTarget;
        if (scoreJobs.All(job => !tiers.ContainsKey(job))) return SkywardTiers.Unreadable;
        if (scoreJobs.Any(job => tiers.TryGetValue(job, out var row) && row.Clamp(scoreTarget) != scoreTarget))
            return L("Check the score target and the class achievement thresholds.");
        confirmed.Clear();
        scoreWeather.Clear();
        stockWait.Clear();
        solveBy = planAfter = default;
        scoreJob = 0;
        playingCard = false;
        ingredient = null;
        return null;
    }

    private void ChooseSkyward()
    {
        if (SkywardPlan.Next(scoreJobs, confirmed, scoreTarget, skipped) is not { } next)
        {
            if (DiademAccess.Inside) { Leave(); return; }
            if (skipped.Count == 0) Stop(L($"Every ticked class at level 80 or above has reached {scoreTarget:N0} skyward points."));
            else Stop(L($"Skyward score finished. Reached the target with {scoreJobs.Length - skipped.Count} of {scoreJobs.Length} classes."), true);
            return;
        }
        if (next != scoreJob)
        {
            scoreJob = next;
            refusedRecipes.Clear();
            lastRefusal = null;
            solveBy = planAfter = default;
            gathered = false;
            target = null;
            goalCount = 0;
        }
        if (!Stock.BagsReady()) { WaitForStock(DateTime.UtcNow); return; }
        if (ClassJobs.IsGatherer(scoreJob)) stockWait.Clear();
        if (core.Plans.Catalog is not { } catalog) { SkipClass(L("The game catalogue is unavailable.")); return; }
        var level = GameState.JobLevel(scoreJob);
        if (SkywardPlan.LockedReason(level) is { } why) { SkipClass(why); return; }
        if (!catalog.Part<RestorationSupplies>().Tiers.ContainsKey(scoreJob)) { SkipClass(SkywardTiers.Unreadable); return; }
        if (GameState.BestGearset(scoreJob) < 0)
        { SkipClass(L($"There's no gearset saved for {JobNames.Of(scoreJob)}.")); return; }
        var work = SkywardPlan.Work(scoreJob, confirmed.TryGetValue(scoreJob, out var score) ? score : null, scoreTarget);
        if (work == SkywardWork.Read) { RequestScore(); return; }
        if (work == SkywardWork.Inspect) ScoreGathering(catalog, score);
        else if (work == SkywardWork.Deliver) ScoreCrafting(catalog, level);
    }

    private void SkipClass(string reason)
    {
        Scores.Cancel();
        if (Fortune.AwaitingScore) Fortune.Stop();
        playingCard = false;
        skipped[scoreJob] = reason;
        target = null;
        gathered = false;
        goalCount = 0;
        Move(Step.Choose, L($"Skipped {JobNames.Of(scoreJob)}. {reason}"));
    }

    private void WaitForStock(DateTime now)
    {
        if (stockWait.Expired(scoreJob, now)) { SkipClass(L("Your bags did not finish loading.")); return; }
        Status = L("Wait for your bags to finish loading.");
        planAfter = now.AddMilliseconds(500);
    }

    private void RefuseRecipe(string reason)
    {
        refusedRecipes.Add(scoreRecipe);
        lastRefusal = reason;
        target = null;
        goalCount = 0;
        Move(Step.Choose, reason);
    }

    // Each read has its own deadline outside the NPC interaction. Recheck the baseline
    // after gathering or crafting, before opening the window that can spend the items.
    private void RequestScore(ScoreStep phase = ScoreStep.Initial)
    {
        var ceiling = scoreIngredient ? core.Plans.Catalog?.Part<RestorationSupplies>().Tiers.GetValueOrDefault(scoreJob)?.Third : null;
        scoreCheck = phase == ScoreStep.AfterTrade
            ? SkywardCheck.AfterTrade(DateTime.UtcNow, confirmed, scoreJob, ceiling) : new(DateTime.UtcNow);
        scoreStep = phase == ScoreStep.AfterTrade && scoreCheck.Before == null ? ScoreStep.Initial : phase;
        Scores.Request(scoreJob);
        Move(Step.ReadScore, L($"Checking the skyward score for {JobNames.Of(scoreJob)}"));
    }

    private void ReadScore(DateTime now)
    {
        var result = scoreCheck.Poll(now, Scores.For(scoreJob)?.Score);
        if (result == ScoreResult.Wait) return;
        if (result == ScoreResult.Retry) { Scores.Request(scoreJob, retry: true); return; }
        if (scoreCheck.Last is not { } score)
        {
            ClassFailure(Scores.Problem, safety: scoreStep == ScoreStep.AfterTrade, review: true);
            return;
        }
        if (result == ScoreResult.NoIncrease && scoreCheck.Before is { } baseline &&
            SkywardPlan.TurnInProblem(baseline, score) is { } noIncrease)
        {
            ClassFailure(noIncrease, safety: true);
            return;
        }
        if (scoreStep is ScoreStep.BeforeInspection or ScoreStep.BeforeDelivery &&
            confirmed.TryGetValue(scoreJob, out var before) && SkywardPlan.BeforeTradeProblem(before, score) is { } problem)
        { ClassFailure(problem, safety: true); return; }
        confirmed[scoreJob] = score;
        if (scoreStep == ScoreStep.BeforeInspection) { StartInspection(); return; }
        if (scoreStep == ScoreStep.BeforeDelivery)
        {
            Fortune.ResumeDelivery();
            Move(Step.Fortune, Fortune.Status);
            return;
        }
        var afterTrade = scoreStep == ScoreStep.AfterTrade;
        if (scoreIngredient) { AfterSupplyInspection(); return; }
        Move(Step.Choose, L($"{JobNames.Of(scoreJob)} · {score:N0} of {scoreTarget:N0} skyward points"));
        if (afterTrade && ClassJobs.IsCrafter(scoreJob) && Fortune.EarnedBalance is { } cards &&
            KupoFortune.SkywardDraws(cards, earned: true, playCards) > 0)
        {
            playingCard = true;
            Move(Step.Fortune, cards == KupoFortune.CardLimit ? L("Playing all ten kupo vouchers") : L("Playing the newly earned kupo voucher"));
            Fortune.Begin(stamp, forScore: true, earnedBalance: cards);
        }
    }

    private void ScoreGathering(GameCatalog catalog, int score)
    {
        var room = 10_000 - Scrips;
        if (gathered && target != null)
        {
            var id = target.ItemId;
            var batch = DiademInspection.BatchFor(id);
            inspectLimit = SkywardPlan.ToInspect(GameState.BagCount(id, false), rawAtStart, inspectLimit, batch,
                DiademInspection.ScripsFor(id), room);
            if (inspectLimit > 0) { Inspect(); return; }
            // An umbral node is good for one harvest. Don't wait at a depleted point for another weather cycle.
            if (DiademAccess.Inside && target.Weather != 0) scoreWeather.Empty(target);
            else if (DiademAccess.Inside) { SkipClass(L("Gathering did not produce an inspectable batch.")); return; }
            gathered = false;
        }
        var weather = scoreWeather.Current;
        if (scoreJob == FishAccess.Fisher && FishingBlocker() is { } blocker) { SkipClass(blocker); return; }
        var resources = catalog.Part<DiademResources>();
        var candidates = resources.Targets.Where(t => t.Job == scoreJob && CanEquip(t) && HasBait(t))
            .Select(t => new SkywardOption(t.ItemId, DiademInspection.PointsFor(t.ItemId), DiademInspection.BatchFor(t.ItemId),
                SecondsPerItem(t, resources, catalog.Gather), t.Weather))
            .Where(c => DiademInspection.ScripsFor(c.Id) > 0).ToArray();
        var pick = SkywardPlan.Best(candidates.Where(c => DiademInspection.ScripsFor(c.Id) <= room), weather, scoreWeather.Depleted);
        if (pick == null)
        {
            SkipClass(SkywardPlan.Best(candidates, weather, scoreWeather.Depleted) != null ? L("Spend some skybuilders’ scrips before inspecting this batch.")
                : L($"No scoring material is available for {JobNames.Of(scoreJob)}. Check your gear and bait."));
            return;
        }
        target = resources.Targets.FirstOrDefault(t => t.ItemId == pick.Id);
        if (target == null) { SkipClass(L("The gathering target is unavailable.")); return; }
        var sets = pick.TripSets(scoreTarget - score, DiademInspection.ScripsFor(pick.Id), room, scoreJob == FishAccess.Fisher);
        if (target.Bait != 0) sets = Math.Min(sets, GameState.BagCount(target.Bait));
        quantity = goalCount = inspectLimit = sets * pick.Batch;
        rawAtStart = GameState.BagCount(pick.Id, false);
        PrepareGear();
    }

    private double SecondsPerItem(DiademTarget item, DiademResources resources, GatherData fishing)
    {
        if (item.Job == FishAccess.Fisher)
            return fishing.Fish(item.ItemId) is { } fish ? BaitNeeds.SecondsPerCatch(fish, fishing.Fish) : 0;
        return SkywardPlan.SecondsPerLandItem(item, resources.Nodes, core.Config.Timings.GatheredPerMinute);
    }

    private void ScoreCrafting(GameCatalog catalog, int level)
    {
        if (!core.Config.Stock.Inventory) { SkipClass(L("Turn on inventory stock before gathering ingredients for Potkin.")); return; }
        if (Fortune.Production == null) { SkipClass(L("The crafting service isn't loaded.")); return; }
        var now = DateTime.UtcNow;
        if (now < planAfter) return;
        if (Stock.ForRecipes(core.Config) is not { } stock) { WaitForStock(now); return; }
        stockWait.Clear();
        var rows = catalog.Part<RestorationSupplies>().Rows.Where(r => r.JobId == scoreJob && r.Eligible(level) && r.HighPoints > 0);
        var weather = scoreWeather.Current;
        var waiting = false;
        string? reason = null;
        var trips = new Dictionary<uint, (DiademTarget Item, DiademRequest Need)>();
        var options = new List<SkywardOption>();
        foreach (var row in rows)
        {
            if (refusedRecipes.Contains(row.RecipeId)) continue;
            if (catalog.Recipe(row.RecipeId) is not { } craft)
            { reason ??= L("The recipe could not be read from the game data."); continue; }
            if (IngredientCost(catalog, craft, weather, stock, out var ingredients) is { } blocked)
            { reason ??= blocked; continue; }
            var rotation = core.Plans.CollectableRotation(craft, row.HighCollectability * 10);
            if (rotation == null) { reason ??= L("Check your crafting stats and specialist requirements on the Character page."); continue; }
            if (!rotation.IsCompleted) { waiting = true; continue; }
            if (!rotation.IsCompletedSuccessfully || rotation.Result.FinalQuality < row.MinCollectability * 10)
            { reason ??= L("Raphael couldn't find a rotation that reaches the required collectability."); continue; }
            if (!row.Fits(Scrips, row.HighCollectability, ingredients.Scrips))
            { reason ??= L("Spend some skybuilders' scrips before handing this item to Potkin."); continue; }
            var timing = core.Config.Timings;
            var seconds = rotation.Result.Actions.Count * timing.SecondsPerAction + timing.SecondsBetweenCrafts;
            options.Add(new(row.RecipeId, row.Points(rotation.Result.FinalQuality / 10), 1, seconds + ingredients.Seconds));
            if (ingredients.Item != null) trips[row.RecipeId] = (ingredients.Item, ingredients.Need);
        }
        if (waiting && (solveBy == default || now < solveBy))
        {
            if (solveBy == default) solveBy = now.AddSeconds(60);
            planAfter = now.AddMilliseconds(500);
            Status = L("Comparing Restoration deliveries with Raphael");
            return;
        }
        solveBy = default;
        if (SkywardPlan.Best(options, 0, refusedRecipes) is not { } pick || catalog.Recipe(pick.Id) is not { } recipeInfo)
        {
            SkipClass(lastRefusal ?? reason ?? (waiting ? L("Raphael didn't finish comparing deliveries in time.")
                : L($"No scoring delivery is available for {JobNames.Of(scoreJob)} at this level.")));
            return;
        }
        scoreRecipe = pick.Id;
        if (trips.TryGetValue(pick.Id, out var trip))
        {
            target = trip.Item;
            goalCount = trip.Need.Count;
            if (!DiademAccess.Inside)
            {
                // The weather is only known on entry. Re-rank then, before committing to a gathering trip.
                PrepareGear();
                return;
            }
            ingredient = core.DiademSupply.GatherFor(this, trip.Need);
            Move(Step.Ingredient, L($"Gathering materials for {catalog.ItemName(recipeInfo.ItemId)}"));
            return;
        }
        if (DiademAccess.Inside) { Leave(); return; }
        target = null;
        goalCount = 0;
        Move(Step.Fortune, L("Preparing for Potkin's supplies"));
        Fortune.Begin(stamp, pick.Id, forScore: true);
    }

    private static string? FishingBlocker()
        => SkywardPlan.AutoHookProblem(OtherPlugins.State, OtherPlugins.Paused) ?? OtherPlugins.StartBlocker(RunWork.Fishing);

    // Cost the exact trip that will run. Only count planned Diadem supplies as on hand
    // for the ordinary production preview, never for a real craft or its receipt.
    private string? IngredientCost(GameCatalog catalog, RecipeInfo craft, uint weather, RecipeStock stock,
        out (double Seconds, int Scrips, DiademTarget? Item, DiademRequest Need) cost)
    {
        cost = default;
        var resources = catalog.Part<DiademResources>();
        var available = new Dictionary<uint, int>(stock.Available);
        foreach (var part in craft.Ingredients)
        {
            var raw = DiademInspection.RawFor(part.ItemId);
            if (raw == 0) continue;
            var missing = part.Amount - stock.Available.GetValueOrDefault(part.ItemId);
            if (missing <= 0) continue;
            var item = resources.Targets.FirstOrDefault(t => t.ItemId == raw);
            if (item == null) return L($"Can't obtain {catalog.ItemName(part.ItemId)}.");
            if (scoreWeather.Depleted.Contains(raw)) return L($"Could not find an available node for {item.Name}.");
            if (item.Weather != 0 && item.Weather != weather) return L($"{item.Name} needs different weather.");
            if (!CanEquip(item) || SkywardPlan.LockedReason(GameState.JobLevel(item.Job)) != null)
                return L($"Check your level and gearset for {JobNames.Of(item.Job)} to gather {item.Name}.");
            if (item.Job == FishAccess.Fisher && SkywardPlan.FishingProblem(item, FisherTicked,
                Reservations.Free(core.Config, item.Bait), FishingBlocker()) is { } why) return why;
            if (DiademInspection.PointsFor(raw) > 0 && !catalog.Part<RestorationSupplies>().Tiers.ContainsKey(item.Job))
                return SkywardTiers.Unreadable;
            var need = new DiademRequest(raw, missing, Inspected: true);
            var batch = DiademInspection.BatchFor(raw);
            var units = need.RawNeeded(batch);
            var seconds = SecondsPerItem(item, resources, catalog.Gather);
            if (units <= 0 || seconds <= 0 || !double.IsFinite(seconds)) return L($"Can't obtain {item.Name}.");
            cost.Scrips += units / batch * DiademInspection.ScripsFor(raw);
            cost.Seconds += units * seconds;
            if (cost.Item == null || item.Weather != 0 && cost.Item.Weather == 0)
                (cost.Item, cost.Need) = (item, need);
            available[part.ItemId] = part.Amount;
        }

        var plan = Planner.CraftOnce(craft, catalog, available, core.Plans.OptionsFor(catalog));
        var gil = RunGil.Spendable(Fortune.Production?.GilLeft, GameState.BagCount(1));
        var fishing = FisherTicked ? FishingBlocker() : L("Tick Fisher to catch the fish for this recipe.");
        if (SkywardPlan.SupplyProblem(plan, catalog, gil, core.Config.Fishing.FishForReduction, fishing) is { } problem)
            return problem;
        return Readiness.Check(plan, catalog, core.Plans.Profile, core.Config, (_, _) => null, core.Plans.Outlook)
            .FirstOrDefault(issue => issue.Blocking)?.Text;
    }

    private void GetIngredient()
    {
        if (ingredient == null) { RefuseRecipe(L("The gathering target is unavailable.")); return; }
        ingredient.Tick();
        Status = ingredient.Status;
        if (ingredient.Result == DiademResult.Working) return;
        var completed = ingredient;
        ingredient = null;
        if (completed.Result == DiademResult.Done) { Move(Step.Choose, L("Inspection complete")); return; }
        switch (SkywardPlan.SupplyFailure(completed))
        {
            case SkywardFailure.Stop: Stop(Status, true); break;
            case SkywardFailure.SkipClass: SkipClass(Status); break;
            case SkywardFailure.RefuseRecipe:
                // A depleted ingredient rules out its recipes only while this weather lasts.
                if (target != null && scoreWeather.Depleted.Contains(target.ItemId)) Move(Step.Choose, Status);
                else RefuseRecipe(Status);
                break;
        }
    }
}
