using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers.Fishing;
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
    // The rest of this Diadem visit's requests, the deliveries it gathers for and the crafts of each still to make.
    private readonly Queue<(DiademTarget Item, DiademRequest Need)> visit = new();
    private readonly Dictionary<uint, int> batchLeft = new();
    private readonly Dictionary<uint, HashSet<uint>> batchMaterials = new();
    private List<(uint Recipe, int Crafts)> batchPlan = [];
    // Raw items this run gathered and hasn't inspected yet, by item. They outlive a failed visit.
    private readonly Dictionary<uint, int> heldRaw = new();
    private readonly HashSet<uint> flushTried = [];
    private (uint Raw, int Before, bool Flush)? asked;
    private uint lastRaw;
    private DateTime gearWaitUntil;
    /// <summary>The class the skyward run works on now, or 0.</summary>
    public uint ScoreJob => Active && goal == DiademGoal.Skyward ? scoreJob : 0;
    /// <summary>The delivery being crafted or gathered for, or 0.</summary>
    public uint ScoreRecipe => ScoreJob != 0 && ClassJobs.IsCrafter(scoreJob) ? scoreRecipe : 0;
    /// <summary>The deliveries the last Diadem visit gathered for, and how many of each.</summary>
    public IReadOnlyList<(uint Recipe, int Crafts)> BatchPlan => ScoreJob != 0 ? batchPlan : [];

    private void ClearBatch()
    {
        visit.Clear();
        batchLeft.Clear();
        batchMaterials.Clear();
        batchPlan = [];
        gearWaitUntil = default;
    }

    private int HeldFor(uint raw) => Math.Min(heldRaw.GetValueOrDefault(raw), GameState.BagCount(raw, false));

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
        ClearBatch();
        heldRaw.Clear();
        flushTried.Clear();
        asked = null;
        gearWaitUntil = default;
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
            ClearBatch();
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
        // Raw items left by a visit that stopped part-way are inspected before anything is ranked or gathered again.
        if (ClassJobs.IsCrafter(scoreJob) && !DiademAccess.Inside && visit.Count == 0 && InspectHeld(catalog)) return;
        if (work == SkywardWork.Inspect) ScoreGathering(catalog, score);
        else if (work == SkywardWork.Deliver) ScoreCrafting(catalog, level, score);
    }

    private void SkipClass(string reason)
    {
        Scores.Cancel();
        if (Fortune.AwaitingScore) Fortune.Stop();
        playingCard = false;
        skipped[scoreJob] = reason;
        ClearBatch();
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

    private void RefuseRecipe(string reason, IEnumerable<uint>? recipes = null)
    {
        var refused = recipes?.ToArray() ?? [scoreRecipe];
        refusedRecipes.UnionWith(refused);
        foreach (var id in refused) batchLeft.Remove(id);
        if (batchLeft.Count == 0) batchPlan = [];
        visit.Clear();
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
        if (afterTrade && ClassJobs.IsCrafter(scoreJob) && batchLeft.GetValueOrDefault(scoreRecipe) > 0) batchLeft[scoreRecipe]--;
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
        var room = SkybuilderScrips.Cap - Scrips;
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

    private void ScoreCrafting(GameCatalog catalog, int level, int score)
    {
        if (!core.Config.Stock.Inventory) { SkipClass(L("Turn on inventory stock before gathering ingredients for Potkin.")); return; }
        if (Fortune.Production == null) { SkipClass(L("The crafting service isn't loaded.")); return; }
        var now = DateTime.UtcNow;
        if (now < planAfter) return;
        if (Stock.ForRecipes(core.Config) is not { } stock) { WaitForStock(now); return; }
        stockWait.Clear();
        // Finish the visit's queue before ranking again. The next trip can't start with the rod still out.
        if (visit.Count > 0)
        {
            if (Fisher.GearInUse || core.Angler.Active)
            {
                if (gearWaitUntil == default) gearWaitUntil = now.AddSeconds(30);
                if (now < gearWaitUntil) { Status = L("Put away your fishing gear first."); planAfter = now.AddMilliseconds(500); return; }
                // The rod stayed out after the last catch: give up the deliveries that needed the fish.
                gearWaitUntil = default;
                RefuseRecipe(L("Put away your fishing gear first."), batchMaterials.TryGetValue(lastRaw, out var anglers) ? anglers : null);
                return;
            }
            gearWaitUntil = default;
            GatherNext();
            return;
        }
        // Only the deliveries ticked on the score card, for the lead and the rest of the batch alike.
        var rows = SkywardPlan.Deliveries(catalog.Part<RestorationSupplies>().Rows, scoreJob, level, Settings.SkywardDeliveries);
        var resources = catalog.Part<DiademResources>();
        var weather = scoreWeather.Current;
        var waiting = false;
        string? reason = null;
        var trips = new Dictionary<uint, List<(DiademTarget Item, DiademRequest Need)>>();
        var costs = new Dictionary<uint, (RecipeInfo Craft, CraftCost Cost, bool Single)>();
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
            var rating = rotation.Result.FinalQuality / 10;
            options.Add(new(row.RecipeId, row.Points(rating), 1, seconds + ingredients.Seconds));
            var shape = PerCraft(craft, resources, stock);
            costs[row.RecipeId] = (craft, new(row.RecipeId, row.Points(rating), row.Reward(rating), shape.Materials), shape.Single);
            if (ingredients.Trip.Count > 0) trips[row.RecipeId] = ingredients.Trip;
        }
        if (waiting && (solveBy == default || now < solveBy))
        {
            if (solveBy == default) solveBy = now.AddSeconds(60);
            planAfter = now.AddMilliseconds(500);
            Status = L("Comparing Restoration deliveries with Raphael");
            return;
        }
        solveBy = default;
        var ready = SkywardPlan.BatchPool(options, batchLeft, trips.Keys.ToHashSet());
        if (!ready.Any(o => batchLeft.GetValueOrDefault(o.Id) > 0 && !trips.ContainsKey(o.Id))) ClearBatch();
        if (SkywardPlan.Best(ready, 0, refusedRecipes) is not { } pick || catalog.Recipe(pick.Id) is not { } recipeInfo)
        {
            SkipClass(lastRefusal ?? reason ?? (waiting ? L("Raphael didn't finish comparing deliveries in time.")
                : L($"No scoring delivery is available for {JobNames.Of(scoreJob)} at this level.")));
            return;
        }
        scoreRecipe = pick.Id;
        if (trips.TryGetValue(pick.Id, out var trip))
        {
            target = trip[0].Item;
            goalCount = trip[0].Need.Count;
            var inside = DiademAccess.Inside;
            if (!inside && trip.Any(t => HeldFor(t.Item.ItemId) < t.Need.RawNeeded(DiademInspection.BatchFor(t.Item.ItemId))))
            {
                // The weather is only known on entry. Re-rank then, before committing to a gathering trip.
                PrepareGear();
                return;
            }
            // Outside, everything is already in the bags from an earlier visit: inspect it without entering.
            PlanVisit(catalog, pick, trip, costs, stock, weather, score, mix: inside);
            var crafts = batchPlan.Sum(p => p.Crafts);
            DebugLog.Write(Key, "visit batch: " + string.Join(", ", batchPlan.Select(p => $"recipe {p.Recipe} x{p.Crafts}")) +
                $"; {visit.Count} requests");
            GatherNext(batchPlan.Count == 1 && crafts == 1 ? L($"Gathering materials for {catalog.ItemName(recipeInfo.ItemId)}")
                : L($"Gathering materials for {crafts:N0} deliveries in one visit"));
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
        out (double Seconds, int Scrips, List<(DiademTarget Item, DiademRequest Need)> Trip) cost)
    {
        cost = (0, 0, []);
        var resources = catalog.Part<DiademResources>();
        var available = new Dictionary<uint, int>(stock.Available);
        foreach (var part in craft.Ingredients)
        {
            var raw = DiademInspection.RawFor(part.ItemId);
            if (raw == 0) continue;
            var missing = part.Amount - stock.Available.GetValueOrDefault(part.ItemId);
            if (missing <= 0) continue;
            if (MaterialProblem(catalog, resources, part.ItemId, raw, weather) is { } why) return why;
            var item = resources.Targets.First(t => t.ItemId == raw);
            var need = new DiademRequest(raw, missing, Inspected: true);
            var batch = DiademInspection.BatchFor(raw);
            var units = need.RawNeeded(batch);
            var seconds = SecondsPerItem(item, resources, catalog.Gather);
            if (units <= 0 || seconds <= 0 || !double.IsFinite(seconds)) return L($"Can't obtain {item.Name}.");
            cost.Scrips += units / batch * DiademInspection.ScripsFor(raw);
            cost.Seconds += units * seconds;
            AddToTrip(cost.Trip, item, need);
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

    // A weather material goes first: its node lasts only while the weather does.
    private static void AddToTrip(List<(DiademTarget Item, DiademRequest Need)> trip, DiademTarget item, DiademRequest need)
    {
        if (item.Weather != 0) trip.Insert(0, (item, need));
        else trip.Add((item, need));
    }

    private string? MaterialProblem(GameCatalog catalog, DiademResources resources, uint part, uint raw, uint weather)
    {
        var item = resources.Targets.FirstOrDefault(t => t.ItemId == raw);
        if (item == null) return L($"Can't obtain {catalog.ItemName(part)}.");
        if (scoreWeather.Depleted.Contains(raw)) return L($"Could not find an available node for {item.Name}.");
        if (item.Weather != 0 && item.Weather != weather) return L($"{item.Name} needs different weather.");
        if (!CanEquip(item) || SkywardPlan.LockedReason(GameState.JobLevel(item.Job)) != null)
            return L($"Check your level and gearset for {JobNames.Of(item.Job)} to gather {item.Name}.");
        if (item.Job == FishAccess.Fisher && SkywardPlan.FishingProblem(item, FisherTicked,
            Reservations.Free(core.Config, item.Bait), FishingBlocker()) is { } why) return why;
        if (DiademInspection.PointsFor(raw) > 0 && !catalog.Part<RestorationSupplies>().Tiers.ContainsKey(item.Job))
            return SkywardTiers.Unreadable;
        return null;
    }

    // The Diadem materials of one craft, whatever is in the bags. A weather or fishing material keeps the visit to one
    // craft: an umbral or clouded node gives one harvest, and fishing has its own time and bait limits (TripSets).
    private static (List<CraftMaterial> Materials, bool Single) PerCraft(RecipeInfo craft, DiademResources resources, RecipeStock stock)
    {
        var materials = new List<CraftMaterial>();
        var single = false;
        foreach (var part in craft.Ingredients)
        {
            var raw = DiademInspection.RawFor(part.ItemId);
            if (raw == 0) continue;
            materials.Add(new(raw, part.Amount, DiademInspection.BatchFor(raw), DiademInspection.ScripsFor(raw),
                stock.Available.GetValueOrDefault(part.ItemId)));
            single |= resources.Targets.FirstOrDefault(t => t.ItemId == raw) is { } item && (item.Weather != 0 || item.Job == FishAccess.Fisher);
        }
        return (materials, single);
    }

    // Size the visit: the pick first, then further deliveries while the score, scrips, bag slots and raw items allow.
    // Anything that can't join falls back to the pick's own one-craft trip, as before batching.
    private void PlanVisit(GameCatalog catalog, SkywardOption pick, List<(DiademTarget Item, DiademRequest Need)> single,
        Dictionary<uint, (RecipeInfo Craft, CraftCost Cost, bool Single)> costs, RecipeStock stock, uint weather, int score, bool mix)
    {
        var trip = single;
        List<(uint Recipe, int Crafts)> plan = [(pick.Id, 1)];
        if (mix && !costs[pick.Id].Single)
        {
            var others = costs.Values.Where(c => !c.Single && !refusedRecipes.Contains(c.Cost.Id)).Select(c => c.Cost);
            var sized = SkywardPlan.CraftMix(SkywardPlan.BatchOrder(others, pick.Id), scoreTarget - score, Scrips,
                Stock.FreeSlots(), core.Config.Security.MinFreeSlots);
            // The pick always leads. If a further delivery can't join, try the pick's own crafts alone.
            var full = sized.Count > 1 ? BatchTrip(catalog, sized.Select(m => (costs[m.Id].Craft, m.Crafts)), stock, weather) : null;
            if (full is not { Count: > 0 } && sized.Count > 0 && sized[0].Crafts > 1)
            {
                sized = [sized[0]];
                full = BatchTrip(catalog, [(costs[pick.Id].Craft, sized[0].Crafts)], stock, weather);
            }
            if (full is { Count: > 0 } && sized[0].Id == pick.Id)
            {
                trip = full;
                plan = sized;
            }
        }
        ClearBatch();
        foreach (var (recipe, crafts) in plan)
        {
            batchLeft[recipe] = crafts;
            foreach (var m in costs[recipe].Cost.Materials)
            {
                if (!batchMaterials.TryGetValue(m.Id, out var owners)) batchMaterials[m.Id] = owners = [];
                owners.Add(recipe);
            }
        }
        batchPlan = plan;
        foreach (var request in SkywardPlan.VisitOrder(trip, item => DiademInspection.BatchFor(item.ItemId), item => HeldFor(item.ItemId)))
            visit.Enqueue(request);
    }

    // Every Diadem material the mix still lacks, summed over its crafts, once the other ingredients, crystals and gil
    // for all of its crafts are checked. Null when the mix can't be made or a material can't be gathered now.
    private List<(DiademTarget Item, DiademRequest Need)>? BatchTrip(GameCatalog catalog, IEnumerable<(RecipeInfo Craft, int Crafts)> mix,
        RecipeStock stock, uint weather)
    {
        var resources = catalog.Part<DiademResources>();
        var needed = new Dictionary<uint, long>();
        var order = new Order();
        foreach (var (craft, crafts) in mix)
        {
            order.Add(craft.ItemId, crafts, craft.RecipeId, hq: false);
            foreach (var part in craft.Ingredients)
                if (DiademInspection.RawFor(part.ItemId) != 0)
                    needed[part.ItemId] = needed.GetValueOrDefault(part.ItemId) + (long)part.Amount * crafts;
        }
        var trip = new List<(DiademTarget Item, DiademRequest Need)>();
        var available = new Dictionary<uint, int>(stock.Available);
        foreach (var (part, count) in needed)
        {
            if (count > int.MaxValue) return null;
            available[part] = Math.Max(available.GetValueOrDefault(part), (int)count);
            var missing = count - stock.Available.GetValueOrDefault(part);
            if (missing <= 0) continue;
            var raw = DiademInspection.RawFor(part);
            if (MaterialProblem(catalog, resources, part, raw, weather) != null) return null;
            var need = new DiademRequest(raw, (int)missing, Inspected: true);
            if (need.RawNeeded(DiademInspection.BatchFor(raw)) <= 0) return null;
            AddToTrip(trip, resources.Targets.First(t => t.ItemId == raw), need);
        }
        // The Diadem materials count as on hand, as for one craft in IngredientCost. Potkin's crafts share the gil limit.
        var plan = Planner.Build(order, catalog, available, core.Plans.OptionsFor(catalog));
        var gil = RunGil.Spendable(Fortune.Production?.GilLeft, GameState.BagCount(1));
        var fishing = FisherTicked ? FishingBlocker() : L("Tick Fisher to catch the fish for this recipe.");
        if (SkywardPlan.SupplyProblem(plan, catalog, gil, core.Config.Fishing.FishForReduction, fishing) != null ||
            Readiness.Check(plan, catalog, core.Plans.Profile, core.Config, (_, _) => null, core.Plans.Outlook).Any(issue => issue.Blocking))
            return null;
        return trip;
    }

    // Whole sets of raw items held from a visit that stopped part-way, one material at a time.
    private bool InspectHeld(GameCatalog catalog)
    {
        foreach (var raw in heldRaw.Keys.ToArray())
        {
            if (flushTried.Contains(raw)) continue;
            var count = SkywardPlan.HeldInspection(HeldFor(raw), DiademInspection.BatchFor(raw), DiademInspection.ScripsFor(raw), Scrips);
            if (count == 0) continue;
            if (catalog.Part<DiademResources>().Targets.FirstOrDefault(t => t.ItemId == raw) is not { } item) { heldRaw.Remove(raw); continue; }
            visit.Enqueue((item, new DiademRequest(raw, count, Inspected: true, Held: count)));
            GatherNext(L("Going to Flotpassant for inspection"), flush: true);
            return true;
        }
        return false;
    }

    private void GatherNext(string? status = null, bool flush = false)
    {
        var (item, need) = visit.Dequeue();
        target = item;
        goalCount = need.RawNeeded(DiademInspection.BatchFor(item.ItemId));
        asked = (item.ItemId, GameState.BagCount(item.ItemId, false), flush);
        ingredient = core.DiademSupply.GatherFor(this, need);
        Move(Step.Ingredient, status ?? (need.Held > 0 && need.Held >= goalCount ? L("Going to Flotpassant for inspection") : L($"Gathering {item.Name}")));
    }

    private void GetIngredient()
    {
        if (ingredient == null) { RefuseRecipe(L("The gathering target is unavailable.")); return; }
        ingredient.Tick();
        Status = ingredient.Status;
        if (ingredient.Result == DiademResult.Working) return;
        var completed = ingredient;
        ingredient = null;
        // Keep count of raw items gathered but not yet inspected, so a later visit inspects them instead of gathering again.
        var flushed = false;
        if (asked is { } was)
        {
            var held = Math.Max(0, heldRaw.GetValueOrDefault(was.Raw) + GameState.BagCount(was.Raw, false) - was.Before);
            if (held > 0) heldRaw[was.Raw] = held; else heldRaw.Remove(was.Raw);
            // One try for leftovers on their own; a later visit's VisitOrder still counts what is left.
            if (was.Flush) flushTried.Add(was.Raw);
            // The inspection may have raised a gatherer's score: read it again before that class trades.
            if (DiademInspection.PointsFor(was.Raw) > 0 && target?.ItemId == was.Raw) confirmed.Remove(target.Job);
            DebugLog.Write(Key, $"visit request for {was.Raw} ended {completed.Result}; {held} raw held for inspection");
            lastRaw = was.Raw;
            flushed = was.Flush;
            asked = null;
        }
        if (completed.Result == DiademResult.Done) { Move(Step.Choose, visit.Count > 0 ? completed.Status : L("Inspection complete")); return; }
        // The queue's held inspections are rebuilt from heldRaw before the next choice.
        visit.Clear();
        if (flushed && SkywardPlan.SupplyFailure(completed) == SkywardFailure.RefuseRecipe) { Move(Step.Choose, Status); return; }
        switch (SkywardPlan.SupplyFailure(completed))
        {
            case SkywardFailure.Stop: Stop(Status, true); break;
            case SkywardFailure.SkipClass: SkipClass(Status); break;
            case SkywardFailure.RefuseRecipe:
                // A depleted ingredient rules out its recipes only while this weather lasts.
                if (target != null && scoreWeather.Depleted.Contains(target.ItemId)) Move(Step.Choose, Status);
                // Refuse the deliveries that need the failed material, not the batch's lead when it doesn't.
                else RefuseRecipe(Status, target != null && batchMaterials.TryGetValue(target.ItemId, out var owners) ? owners.ToArray() : null);
                break;
        }
    }
}
