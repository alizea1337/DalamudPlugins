using System;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Quality at the end of synthesis, including any quality contributed by the ingredients.</summary>
internal static class CraftGoal
{
    /// <summary>Null asks for the maximum. Only a zero target may use a progress-only finish.</summary>
    public static int? Target(RecipeInfo recipe, bool hq, int? requested = null)
        => requested is { } target ? Math.Max(recipe.RequiredQuality, target) : hq ? null : recipe.RequiredQuality;

    internal static int RequiredGain(RecipeInfo recipe, int initialQuality)
        => Math.Max(0, recipe.RequiredQuality - initialQuality);

    /// <summary>The game shows the full quality bar even if the request aimed lower.</summary>
    internal static bool MatchesWindow(RaphaelSolution? solution, int progress, int quality, int durability)
        => solution is { Simulable: true, Sim: { } s } && progress > 0 && durability > 0
            && s.MaxProgress == progress && s.MaxDurability == durability && solution.MaxQuality == quality;

    /// <summary>A completed Normal rotation must clear the game floor. FinalQuality already includes HQ materials.</summary>
    public static bool CanAttempt(RecipeInfo recipe, RaphaelSolution solution)
        => solution.Actions.Count > 0 && (recipe.RequiredQuality == 0
            || solution.MaxQuality >= recipe.RequiredQuality && solution.FinalQuality >= recipe.RequiredQuality);

    public static bool CanPlay(SimSettings settings, in SimState state, SimAction action, CraftCondition condition)
        => RaphaelSim.TryUse(state, action, condition, settings, out var next)
            && (!next.IsFinal(settings) || next.Progress >= settings.MaxProgress && next.Quality >= settings.RequiredGain);

    public static bool CanAttempt(RecipeInfo recipe, RaphaelSolution solution, bool allowExpertRisk, int conditionMask)
        => CanAttempt(recipe, solution) || allowExpertRisk && UseExpert(recipe, solution, conditionMask);

    /// <summary>
    /// Keep a qualifying rotation, especially one using the mission's Steady Hand. Only the difficult
    /// level 100 expert condition sets exercised in the replay are eligible for a risk decision.
    /// </summary>
    public static bool UseExpert(RecipeInfo recipe, RaphaelSolution solution, int conditionMask)
    {
        if (!recipe.Expert || !solution.Simulable || solution.Sim is not { JobLevel: >= 100, Manipulation: true } s
            || conditionMask is not (1523 or 1011 or 995 or 1459) || s.MaxQuality <= 0
            || s.BaseProgress <= 0 || s.BaseQuality <= 0 || solution.MaxQuality < recipe.RequiredQuality
            || s.MaxQuality + solution.InitialQuality < recipe.RequiredQuality || solution.FinalQuality < 0)
            return false;
        var target = recipe.RequiredQuality > 0 ? recipe.RequiredQuality : s.MaxQuality + solution.InitialQuality;
        if (solution.FinalQuality >= target || recipe.RequiredQuality == 0 && s.SteadyHandCharges > 0) return false;

        // Stay within the tested resource and difficulty range. A bad or partial solver response
        // is not a licence to spend the ingredients on a speculative attempt.
        return s.MaxCp >= 600 && s.MaxDurability >= 35 && s.MaxProgress <= 40L * s.BaseProgress
            && target - solution.InitialQuality <= 100L * s.BaseQuality
            && RotationSafety.Check(solution, conditionMask, target) is { Verdict: RotationVerdict.NormalFailure, NormalQuality: not null };
    }

    /// <summary>A final action, never an assumption that repeated Basic Synthesis will work.</summary>
    public static SimAction? Finish(SimSettings settings, in SimState state, CraftCondition condition)
    {
        ReadOnlySpan<SimAction> actions = [SimAction.BasicSynthesis, SimAction.IntensiveSynthesis, SimAction.CarefulSynthesis,
            SimAction.PrudentSynthesis, SimAction.Groundwork, SimAction.DelicateSynthesis];
        foreach (var action in actions)
            if (RaphaelSim.TryUse(state, action, condition, settings, out var end)
                && end.Progress >= settings.MaxProgress && end.Quality >= settings.RequiredGain) return action;
        return null;
    }
}
