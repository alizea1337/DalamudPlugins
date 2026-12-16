using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Fishing;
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
    private uint scoreJob;
    private int scoreTarget;
    private DateTime scoreBy, solveBy, planAfter;
    private DiademOrder? ingredient;
    private bool playingCard, checkingTrade;

    private string? PrepareSkyward(GameCatalog catalog)
    {
        scoreJobs = SkywardPlan.Classes(Settings.SkywardClasses, GameState.JobLevel);
        if (scoreJobs.Length == 0) return L("Tick at least one class at level 80 or above.");
        var tiers = catalog.Part<RestorationSupplies>().Tiers;
        scoreTarget = Settings.SkywardTarget;
        if (scoreJobs.Any(job => !tiers.TryGetValue(job, out var row) || row.Clamp(scoreTarget) != scoreTarget))
            return L("Check the score target and the class achievement thresholds.");
        if (scoreJobs.Any(ClassJobs.IsCrafter) && Fortune.Production == null) return L("The chosen restoration recipe is unavailable.");
        confirmed.Clear();
        solveBy = planAfter = default;
        scoreJob = 0;
        playingCard = false;
        ingredient = null;
        return null;
    }

    private void ChooseSkyward()
    {
        if (core.Plans.Catalog is not { } catalog || !Stock.BagsReady())
        { Stop(L("Wait for your bags to finish loading."), true); return; }
        if (SkywardPlan.Next(scoreJobs, confirmed, scoreTarget) is not { } next)
        { Stop(L($"Every ticked class at level 80 or above has reached {scoreTarget:N0} skyward points.")); return; }
        if (next != scoreJob)
        {
            scoreJob = next;
            gathered = false;
            target = null;
            goalCount = 0;
        }
        var level = GameState.JobLevel(scoreJob);
        if (SkywardPlan.LockedReason(level) is { } why) { Stop(why, true); return; }
        var work = SkywardPlan.Work(scoreJob, confirmed.TryGetValue(scoreJob, out var score) ? score : null, scoreTarget);
        if (work == SkywardWork.Read) { RequestScore(); return; }
        if (GameState.CurrentJob != scoreJob && GameState.BestGearset(scoreJob) < 0)
        { Stop(L($"There's no gearset saved for {JobNames.Of(scoreJob)}."), true); return; }
        if (work == SkywardWork.Inspect) ScoreGathering(catalog, score);
        else if (work == SkywardWork.Deliver) ScoreCrafting(catalog, level);
    }

    private void RequestScore()
    {
        scoreBy = DateTime.UtcNow.AddSeconds(20);
        Scores.Request(scoreJob);
        Move(Step.ReadScore, L($"Checking the skyward score for {JobNames.Of(scoreJob)}"));
    }

    // Gathering and crafting can take a long time. Recheck at the actual button, while all
    // the usual quantity, currency, bag and window checks still run on every attempt.
    private (bool Ready, string? Problem) BeforeScoringTrade()
    {
        if (GameState.CurrentJob != scoreJob)
            return (false, L("The selected class changed before the hand-in. Check your items and restart."));
        if (!checkingTrade)
        {
            Scores.Request(scoreJob);
            checkingTrade = true;
            return default;
        }
        if (Scores.For(scoreJob)?.Score is not { } current) return default;
        checkingTrade = false;
        if (confirmed.TryGetValue(scoreJob, out var before) && SkywardPlan.BeforeTradeProblem(before, current) is { } problem)
            return (false, problem);
        confirmed[scoreJob] = current;
        return (true, null);
    }

    private void ReadScore(DateTime now)
    {
        if (Scores.For(scoreJob)?.Score is not { } score)
        {
            if (now >= scoreBy) Stop(L($"Could not confirm the skyward score for {JobNames.Of(scoreJob)}. Close the Achievements window and try again."), true);
            return;
        }
        bool afterTrade = confirmed.TryGetValue(scoreJob, out var before);
        var ceiling = scoreIngredient ? core.Plans.Catalog?.Part<RestorationSupplies>().Tiers.GetValueOrDefault(scoreJob)?.Third : null;
        if (afterTrade && SkywardPlan.TurnInProblem(before, score, ceiling) is { } problem) { Stop(problem, true); return; }
        confirmed[scoreJob] = score;
        if (scoreIngredient)
        {
            if (approvedTotal >= goalCount) Stop(L("Gathering and inspection complete."));
            else Move(Step.Choose, L("Inspection complete"));
            return;
        }
        Move(Step.Choose, L($"{JobNames.Of(scoreJob)} · {score:N0} of {scoreTarget:N0} skyward points"));
        if (afterTrade && ClassJobs.IsCrafter(scoreJob) && stamp != FortuneStamp.ChooseInGame && Fortune.EarnedBalance is { } cards)
        {
            playingCard = true;
            Move(Step.Fortune, L("Playing the newly earned kupo voucher"));
            Fortune.Begin(stamp, forScore: true, earnedBalance: cards);
        }
    }

    private void ScoreGathering(GameCatalog catalog, int score)
    {
        var room = 10_000 - Scrips;
        uint skip = 0;
        if (gathered && target != null)
        {
            var id = target.ItemId;
            var batch = DiademInspection.BatchFor(id);
            inspectLimit = SkywardPlan.ToInspect(GameState.BagCount(id, false), rawAtStart, inspectLimit, batch,
                DiademInspection.ScripsFor(id), room);
            if (inspectLimit > 0) { Inspect(); return; }
            // An umbral node is good for one harvest. Don't wait at a depleted point for another weather cycle.
            if (DiademAccess.Inside && target.Weather != 0) skip = id;
            else if (DiademAccess.Inside) { Stop(L("Gathering did not produce an inspectable batch."), true); return; }
            gathered = false;
        }
        var weather = DiademAccess.Inside ? DiademGatherer.CurrentWeather() : 0;
        var resources = catalog.Part<DiademResources>();
        var candidates = resources.Targets.Where(t => t.Job == scoreJob && t.ItemId != skip && CanEquip(t) && HasBait(t))
            .Select(t => new SkywardOption(t.ItemId, DiademInspection.PointsFor(t.ItemId), DiademInspection.BatchFor(t.ItemId),
                SecondsPerItem(t, resources, catalog.Gather), t.Weather))
            .Where(c => DiademInspection.ScripsFor(c.Id) > 0).ToArray();
        var pick = SkywardPlan.Best(candidates.Where(c => DiademInspection.ScripsFor(c.Id) <= room), weather);
        if (pick == null)
        {
            Stop(SkywardPlan.Best(candidates, weather) != null ? L("Spend some skybuilders’ scrips before inspecting this batch.")
                : L($"No scoring material is available for {JobNames.Of(scoreJob)}. Check your gear and bait."), true);
            return;
        }
        target = resources.Targets.First(t => t.ItemId == pick.Id);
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
        if (!core.Config.Stock.Inventory) { Stop(L("Turn on inventory stock before gathering ingredients for Potkin."), true); return; }
        var now = DateTime.UtcNow;
        if (now < planAfter) return;
        var rows = catalog.Part<RestorationSupplies>().Rows.Where(r => r.JobId == scoreJob && r.Eligible(level) && r.HighPoints > 0);
        var weather = DiademAccess.Inside ? DiademGatherer.CurrentWeather() : 0;
        var waiting = false;
        var capped = false;
        var options = new List<SkywardOption>();
        foreach (var row in rows)
        {
            if (catalog.Recipe(row.RecipeId) is not { } craft || IngredientCost(catalog, craft, weather) is not { } ingredients) continue;
            var rotation = core.Plans.CollectableRotation(craft, row.HighCollectability * 10);
            if (rotation == null) continue;
            if (!rotation.IsCompleted) { waiting = true; continue; }
            if (!rotation.IsCompletedSuccessfully || rotation.Result.FinalQuality < row.MinCollectability * 10) continue;
            if (!row.Fits(Scrips, row.HighCollectability, ingredients.Scrips)) { capped = true; continue; }
            var timing = core.Config.Timings;
            var seconds = rotation.Result.Actions.Count * timing.SecondsPerAction + timing.SecondsBetweenCrafts;
            options.Add(new(row.RecipeId, row.Points(rotation.Result.FinalQuality / 10), 1, seconds + ingredients.Seconds));
        }
        if (waiting && (solveBy == default || now < solveBy))
        {
            if (solveBy == default) solveBy = now.AddSeconds(60);
            planAfter = now.AddMilliseconds(500);
            Status = L("Comparing Restoration deliveries with Raphael");
            return;
        }
        solveBy = default;
        if (SkywardPlan.Best(options, 0) is not { } pick || catalog.Recipe(pick.Id) is not { } recipeInfo)
        {
            Stop(capped ? L("Spend some skybuilders' scrips before handing this item to Potkin.")
                : L($"No scoring delivery is available for {JobNames.Of(scoreJob)}. Check your character, materials and gearsets."), true);
            return;
        }
        var targets = DiademGatherer.Targets(catalog);
        foreach (var need in MissingMaterials(recipeInfo).OrderByDescending(n => targets.First(t => t.ItemId == n.ItemId).Weather != 0))
        {
            if (!DiademAccess.Inside)
            {
                // The weather is only known on entry. Re-rank then, before committing to a gathering trip.
                if (GameState.BestGearset(scoreJob) < 0)
                { Stop(L($"There's no gearset saved for {JobNames.Of(scoreJob)}."), true); return; }
                target = targets.First(t => t.ItemId == need.ItemId);
                goalCount = need.Count;
                PrepareGear();
                return;
            }
            target = targets.First(t => t.ItemId == need.ItemId);
            goalCount = need.Count;
            ingredient = core.GatherDiadem(this, need);
            Move(Step.Ingredient, L($"Gathering materials for {catalog.ItemName(recipeInfo.ItemId)}"));
            return;
        }
        if (DiademAccess.Inside) { Leave(); return; }
        target = null;
        goalCount = 0;
        Move(Step.Fortune, L("Preparing for Potkin's supplies"));
        Fortune.Begin(FortuneStamp.ChooseInGame, pick.Id, forScore: true);
    }

    private IEnumerable<DiademRequest> MissingMaterials(RecipeInfo recipeInfo)
    {
        foreach (var part in recipeInfo.Ingredients)
        {
            var raw = DiademInspection.RawFor(part.ItemId);
            if (raw == 0) continue; // Ordinary supplies use the hosted production plan and its purchasing rules.
            var missing = part.Amount - Reservations.Free(core.Config, part.ItemId, false);
            if (missing > 0) yield return new(raw, missing, Inspected: true);
        }
    }

    private (double Seconds, int Scrips)? IngredientCost(GameCatalog catalog, RecipeInfo craft, uint weather)
    {
        var resources = catalog.Part<DiademResources>();
        double seconds = 0;
        int scrips = 0;
        foreach (var need in MissingMaterials(craft))
        {
            var item = resources.Targets.FirstOrDefault(t => t.ItemId == need.ItemId);
            if (item == null || item.Weather != 0 && item.Weather != weather || !CanEquip(item) ||
                SkywardPlan.LockedReason(GameState.JobLevel(item.Job)) != null) return null;
            var batch = DiademInspection.BatchFor(item.ItemId);
            var units = need.RawNeeded(batch);
            if (units <= 0) return null;
            scrips += units / batch * DiademInspection.ScripsFor(item.ItemId);
            seconds += units * SecondsPerItem(item, resources, catalog.Gather);
        }
        return (seconds, scrips);
    }

    private void GetIngredient()
    {
        ingredient!.Tick();
        Status = ingredient.Status;
        if (ingredient.Result == DiademResult.Working) return;
        var result = ingredient.Result;
        ingredient = null;
        if (result != DiademResult.Done) { Stop(Status, true); return; }
        Move(Step.Choose, L("Inspection complete"));
    }
}
