using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

internal sealed record CosmicCraftBatch(RecipeInfo Recipe, int Crafts, int SteadyHand, int MaterialMiracle, bool ShareSteadyHand);

// Material Miracle needs adaptation even when the player has turned off risky expert actions.
internal readonly record struct CosmicCraftPolicy(bool React, bool AllowExpertRisk)
{
    public bool ExpertRisk => React && AllowExpertRisk;
    public string RankingKey(string inputs) => $"{inputs}|{React}|{ExpertRisk}";
}

/// <summary>Decide whether the whole mission can be made. A missing solve means it is still pending.</summary>
internal sealed class CosmicCraftPlan(CosmicMission mission, CosmicCraftPolicy policy)
{
    private readonly Dictionary<uint, (int Actions, int ForPart, double Shortfall)> estimates = new();
    private double totalShortfall;

    public int? ActionsFor(uint recipe) => estimates.TryGetValue(recipe, out var item) ? item.Actions : null;
    public int SteadyHandForPart(uint recipe) => estimates.GetValueOrDefault(recipe).ForPart;

    public CosmicCraftPolicy Policy => policy;
    public bool CanAccept(CosmicMission current, CosmicCraftPolicy currentPolicy)
        => policy == currentPolicy && Matches(current, current.ActionCharges, current.ActionCharges);

    public bool Matches(CosmicMission current, int steadyHand, int miracle)
        => mission.Id == current.Id && mission.ClassJob == current.ClassJob && mission.SecondClassJob == current.SecondClassJob
            && mission.Action == current.Action && (current.Mastery || current.Action switch
            {
                StellarAction.SteadyHand => mission.ActionCharges == steadyHand,
                StellarAction.MaterialMiracle => mission.ActionCharges == miracle,
                _ => true,
            });

    public static List<CosmicCraftBatch> Batches(CosmicMission m, CosmicCraftPlan? selected,
        Func<MissionStep, RecipeInfo?> lookup, int steadyHand, int miracle)
    {
        var counts = CosmicPicker.Crafts(m);
        var final = CosmicPicker.FinalSteps(m);
        if (selected?.Matches(m, steadyHand, miracle) != true) selected = null;
        var recipes = new RecipeInfo?[counts.Length];
        for (var i = 0; i < counts.Length; i++)
            if (counts[i] > 0 && (recipes[i] = lookup(m.Steps[i])) == null) return [];
        double Need(RecipeInfo? recipe) => recipe is not { RequiredQuality: > 0 } ? 0
            : selected != null && selected.estimates.TryGetValue(recipe.RecipeId, out var item) ? item.Shortfall : 1;
        var jobs = new List<CosmicCraftBatch>();
        var allocated = 0;
        for (var i = 0; i < counts.Length; i++)
        {
            if (recipes[i] is not { } recipe) continue;
            var perPart = !final[i] && recipe.RequiredQuality > 0 ? selected?.SteadyHandForPart(recipe.RecipeId) ?? 0 : 0;
            var forMiracle = final[i] ? miracle : 0;
            if (!final[i] && miracle > 0 && Need(recipe) is > 0 and var shortfall)
            {
                // Reserve Miracle for the bigger relative gaps in required quality. Unknowns and ties
                // favour the later craft. The worker checks the actual rotation before using a charge.
                var reserve = 0;
                for (var j = i + 1; j < counts.Length; j++)
                    if (Need(recipes[j]) >= shortfall) reserve += counts[j];
                forMiracle = Math.Max(0, miracle - reserve);
            }
            if (perPart == 0)
            {
                jobs.Add(new(recipe, counts[i], final[i] ? steadyHand : 0, forMiracle, final[i]));
                continue;
            }
            // The worker subtracts actual uses across this whole queue. Each part unlocks its own allowance.
            // Final crafts can still share any charges left unused on the parts.
            for (var copy = 0; copy < counts[i]; copy++)
            {
                allocated = Math.Min(steadyHand, allocated + perPart);
                jobs.Add(new(recipe, 1, allocated, forMiracle, false));
            }
        }
        return jobs;
    }

    public static Judgement? Judge(CosmicMission m, MissionRecord? record, Func<uint, int> conditionMask,
        Func<MissionStep, RecipeInfo?> lookup,
        Func<RecipeInfo, int, RaphaelSolution?> solve, CosmicCraftPolicy policy = default,
        Func<uint, string?>? itemName = null)
    {
        var assisted = Assess(m, record, conditionMask, lookup, solve, policy, itemName, true, out var canSave);
        if (!canSave || assisted == null || assisted.CraftPlan is { totalShortfall: 0 }) return assisted;

        // A part may be possible on favourable conditions. Compare the whole chain with the charge
        // on the final instead. The gaps are fractions of required quality, not success probabilities.
        var saved = Assess(m, record, conditionMask, lookup, solve, policy, itemName, false, out _);
        if (saved == null) return null;
        if (saved.CraftPlan == null) return assisted;
        return assisted.CraftPlan == null || saved.CraftPlan.totalShortfall <= assisted.CraftPlan.totalShortfall ? saved : assisted;
    }

    private static Judgement? Assess(CosmicMission m, MissionRecord? record, Func<uint, int> conditionMask,
        Func<MissionStep, RecipeInfo?> lookup,
        Func<RecipeInfo, int, RaphaelSolution?> solve, CosmicCraftPolicy policy,
        Func<uint, string?>? itemName, bool assistParts, out bool canSave)
    {
        string Name(RecipeInfo recipe)
        {
            var name = itemName?.Invoke(recipe.ItemId);
            return string.IsNullOrWhiteSpace(name) ? L($"Recipe {recipe.RecipeId}") : name;
        }

        canSave = false;
        var allowExpertRisk = policy.ExpertRisk;
        var counts = CosmicPicker.Crafts(m);
        var finalStep = CosmicPicker.FinalSteps(m);
        var plan = new CosmicCraftPlan(m, policy);
        var remaining = CosmicPicker.JudgedSteadyHand(m);
        int[]? finalCharges = null;
        var steps = new int[m.Steps.Count];
        RaphaelSolution? final = null;
        (RecipeInfo Recipe, int Quality, double Shortfall)? risk = null;
        // Check the parts before dividing what remains among the objectives. An unaided part that meets its
        // minimum frees every charge for the final crafts, even when it could still gain optional quality.
        foreach (var i in Enumerable.Range(0, counts.Length).OrderBy(i => finalStep[i]))
        {
            if (counts[i] == 0) continue;
            if (lookup(m.Steps[i]) is not { } recipe)
                return new(Tier.None, Basis.Estimated, L($"The recipes of \"{m.Name}\" weren't found."), 0);
            var charges = finalStep[i] ? (finalCharges ??= CosmicPicker.SteadyHandPerCraft(m, remaining))[i] : 0;
            if (solve(recipe, charges) is not { } solution) return null;
            // A saved answer can have quality numbers but no replayable rotation. Use the same
            // preflight as the worker for every allocation before accepting a mission.
            var mask = recipe.RequiredQuality > 0 || recipe.Expert && allowExpertRisk ? conditionMask(recipe.RecipeId) : 0;
            var check = CraftFloors.Assess(recipe, solution, mask, allowExpertRisk);
            if (assistParts && !finalStep[i] && recipe.RequiredQuality > 0)
            {
                // Try the smallest allowance that covers the floor on every copy. The CLI accepts at most three.
                var limit = Math.Min(3, remaining / counts[i]);
                if (limit > 0 && check.State == FloorState.Ready && !CraftGoal.CanAttempt(recipe, solution)) canSave = true;
                while (charges < limit && (check.State != FloorState.Ready || !CraftGoal.CanAttempt(recipe, solution)))
                {
                    if (solve(recipe, ++charges) is not { } assisted) return null;
                    solution = assisted;
                    check = CraftFloors.Assess(recipe, solution, mask, allowExpertRisk);
                }
                remaining -= counts[i] * charges;
            }
            if (check.State == FloorState.Unverified)
                return new(Tier.None, Basis.Estimated, L($"Couldn’t verify the minimum quality for {Name(recipe)}. Check the gearset and the rotation."), 0);
            var shortfall = 0.0;
            var meetsMinimum = CraftGoal.CanAttempt(recipe, solution);
            if (!meetsMinimum && recipe.RequiredQuality > 0 && check.State == FloorState.Ready)
            {
                shortfall = 1.0 - (double)solution.FinalQuality / recipe.RequiredQuality;
                plan.totalShortfall += counts[i] * shortfall;
                if (risk == null || shortfall > risk.Value.Shortfall) risk = (recipe, solution.FinalQuality, shortfall);
            }
            else if (!meetsMinimum)
                return new(Tier.None, Basis.Estimated, recipe.RequiredQuality > 0
                    ? L($"{Name(recipe)} needs {recipe.RequiredQuality:N0} quality. The planned rotation falls short.")
                    : L("no rotation"), 0);
            // A shortfall can trigger a much longer sequence of touches and repairs than the fixed
            // plan. Leave time for those on later recipes too, even when the quality is optional.
            var expert = shortfall > 0 || recipe.RequiredQuality == 0 && allowExpertRisk && CraftGoal.UseExpert(recipe, solution, mask);
            steps[i] = ExpertStrategy.PlannedActions(solution, expert);
            plan.estimates[recipe.RecipeId] = (steps[i], finalStep[i] ? 0 : charges, shortfall);
            if (finalStep[i]) final = solution;
        }
        if (final == null) return new Judgement(Tier.None, Basis.Estimated, L("Not a crafting mission"), 0);
        if (m.Mastery) return CosmicPicker.JudgeMastery(m, record) with { CraftPlan = plan };
        if (risk is { } uncertain)
        {
            // A good record or a full-quality final cannot turn an uncertain part into a gold forecast.
            var floor = CosmicPicker.PredictCraft(uncertain.Quality, uncertain.Recipe.RequiredQuality, null).Tier;
            var result = CosmicPicker.PredictCraft(final.FinalQuality, final.MaxQuality, null).Tier;
            return new Judgement(floor < result ? floor : result, Basis.Estimated,
                L($"{Name(uncertain.Recipe)} needs favourable conditions to reach {uncertain.Recipe.RequiredQuality:N0} quality. The mission may fail."),
                CosmicPicker.CraftSeconds(m, steps)) { CraftPlan = plan };
        }
        var hasMiracle = policy.React && m.Action == StellarAction.MaterialMiracle && m.ActionCharges > 0;
        var (tier, basis) = CosmicPicker.PredictCraft(final.FinalQuality, final.MaxQuality, record, hasMiracle);
        var reason = final.MaxQuality <= 0 ? L("finishing is all it takes")
            : (final.FinalQuality >= final.MaxQuality
                ? L($"best rotation reaches full quality ({final.MaxQuality:N0})")
                : L($"best rotation reaches {final.FinalQuality:N0} of {final.MaxQuality:N0} quality"))
              + (basis == Basis.Learned && tier == Tier.Gold && final.FinalQuality < final.MaxQuality && hasMiracle
                  ? L(", gold with Material Miracle in earlier runs")
                  : basis == Basis.Learned ? L(", judged from earlier runs") : "");
        return new Judgement(tier, basis, reason, CosmicPicker.CraftSeconds(m, steps)) { CraftPlan = plan };
    }
}
