using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

internal sealed unsafe partial class Crafter
{
    private CraftFloors? floors;
    private ExpertStrategy? expertPlan;

    private bool RiskEnabled => core.Config.Crafting.ExpertRiskEnabled;

    internal static CraftFloors CheckList(IEnumerable<CraftJob> jobs)
        => CraftFloors.ForBatch(jobs.Select(j =>
            (new CraftFloor(j.Recipe, j.TargetQuality, j.UseConsumables, j.Cosmic, j.SteadyHand), j.Crafts, j.ShareSteadyHand)));

    private string QualityMessage(FloorCheck check) => QualityMessage(check, core.Plans.Catalog);

    internal static string QualityMessage(FloorCheck check, Data.GameCatalog? catalog)
    {
        if (check.State == FloorState.Waiting) return L("Checking required quality…");
        var r = check.Recipe!;
        var name = catalog?.ItemName(r.ItemId) ?? L($"Recipe {r.RecipeId}");
        return check.State switch
        {
            FloorState.TimedOut => L($"Checking the rotation for {name} took too long."),
            FloorState.Short => L($"{name} needs {r.RequiredQuality:N0} quality. The planned rotation falls short."),
            FloorState.Ready when check.Risk => L($"{name} needs {r.RequiredQuality:N0} quality. Unfavourable conditions can cost you the materials."),
            _ => L($"Couldn’t verify the minimum quality for {name}. Check the gearset and the rotation."),
        };
    }

    // Before even the first part, also check the recipes that will use it. The live solve
    // and the check immediately before Synthesize remain authoritative after any changes.
    private bool QueueReady()
    {
        if (floors == null) return true;
        var check = core.Plans.CheckFloors(floors);
        if (check.State == FloorState.Waiting)
        {
            Status = QualityMessage(check);
            Wait(0.1);
            return false;
        }
        floors = null;
        if (check.State != FloorState.Ready)
        {
            FailedRecipe = check.Recipe!.RecipeId;
            Fail(QualityMessage(check));
            return false;
        }
        WarnIfRisky(check);
        return true;
    }

    private void WarnIfRisky(FloorCheck check)
    {
        if (check is { Risk: true, Recipe: { } recipe } && warnedOnce.Add($"minimum {recipe.RecipeId}"))
            log(QualityMessage(check), true);
    }

    private bool PlanReady(RecipeInfo recipe, RaphaelSolution? solution)
    {
        if (recipe.RequiredQuality == 0) return true;
        var mask = CraftActions.ConditionMask(recipe.RecipeId);
        var check = CraftFloors.Assess(recipe, solution, mask, RiskEnabled);
        if (check.State != FloorState.Ready)
        {
            FailedRecipe = recipe.RecipeId;
            Fail(QualityMessage(check));
            return false;
        }
        WarnIfRisky(check);
        return true;
    }

    private void HandOverQuality()
        => Fail(L("There is no confirmed way to finish this step safely. Finish this craft manually."), reviewResult: true);

    private bool ProtectQuality => Current!.Recipe.RequiredQuality > 0 || expertPlan != null;

    // Decide again at the actual click. Supplies, charges, time and the player's switch can all change
    // between the first plan and opening the recipe. A compulsory shortfall cannot fall back to the macro.
    private bool PrepareQuality(CraftJob job)
    {
        expertPlan = null;
        if (!PlanReady(job.Recipe, planned)) return false;
        var required = job.Recipe.RequiredQuality > 0;
        var rescue = RiskEnabled && job.Recipe.Expert && !normalQualityPart && planned is { } p
            && CraftGoal.UseExpert(job.Recipe, p, CraftActions.ConditionMask(job.Recipe.RecipeId));
        if (!required && !rescue) return true;
        if (StartWatch(out _) is not { } w)
        {
            if (!required) return true;
            FailedRecipe = job.Recipe.RecipeId;
            Fail(QualityMessage(new(FloorState.Unverified, job.Recipe)));
            return false;
        }
        if (!rescue) return true;
        var estimate = ExpertStrategy.EstimatedActions(w.Settings);
        if (!ExpertStrategy.CanStart(w.Settings, RemainingActions(estimate)))
        {
            if (CraftGoal.CanAttempt(job.Recipe, planned!)) return true;
            FailedRecipe = job.Recipe.RecipeId;
            Fail(L("There isn’t enough time to try for the required quality."));
            return false;
        }
        expertPlan = new(w.Settings, CraftActions.ConditionMask(job.Recipe.RecipeId));
        if (warnedOnce.Add($"expert {job.Recipe.RecipeId}"))
            log(L("Trying for higher quality with chance-based actions. A failed craft can cost materials."), true);
        return true;
    }

    private bool ChooseExpert(CraftWatch w, CraftCondition condition)
    {
        if (!RiskEnabled || expertPlan!.Choose(w.Predicted, condition, actionIndex, RemainingActions()) is not { } action)
        {
            HandOverQuality();
            return false;
        }
        // Never queue a continuation across an unconfirmed outcome.
        rotation.RemoveRange(actionIndex, rotation.Count - actionIndex);
        rotation.Add(RaphaelSim.Id(action));
        return true;
    }

    private bool GuardAction(AtkUnitBase* synth)
    {
        if (watch is not { Active: true } w || watchedAt != actionIndex || watchedStep < 1
            || SynthesisStep.Read(synth) != watchedStep || ReadStep(synth) != watchedReading)
        {
            HandOverQuality();
            return false;
        }
        if (expertPlan != null)
        {
            if (!fallback && actionIndex < rotation.Count && RaphaelSim.FromId(rotation[actionIndex]) is { } next
                && expertPlan.CanSend(w.Predicted, next, stepCondition, RiskEnabled, RemainingActions())) return true;
            HandOverQuality();
            return false;
        }
        if (!fallback && actionIndex < rotation.Count && RaphaelSim.FromId(rotation[actionIndex]) is { } action
            && CraftGoal.CanPlay(w.Settings, w.Predicted, action, stepCondition)) return true;

        if (CraftGoal.Finish(w.Settings, w.Predicted, stepCondition) is not { } finish)
        {
            HandOverQuality();
            return false;
        }
        rotation.RemoveRange(actionIndex, rotation.Count - actionIndex);
        rotation.Add(RaphaelSim.Id(finish));
        solveAgainAfterCraft = true;
        fallback = false;
        return true;
    }
}
