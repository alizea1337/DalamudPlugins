using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Crafting;

public enum CraftStart { Click, CheckConsumables, Solve, Stop, Reselect }

internal enum IngredientPick { Ready, Nq, Hq, UpgradeHq, SwapToNq, SwapToHq }

/// <summary>One synthesis. Optional upgrades must leave attempts for corrections in later slots.</summary>
internal struct IngredientSwaps
{
    private const int MaxSwaps = 20;
    private int upgrades;
    private int corrections;

    public bool TrySpend(IngredientPick pick) => pick switch
    {
        IngredientPick.UpgradeHq => ++upgrades <= MaxSwaps,
        IngredientPick.SwapToNq or IngredientPick.SwapToHq => ++corrections <= MaxSwaps,
        _ => true,
    };
}

internal static class CraftStartCheck
{
    /// <summary>A submitted craft is not clicked again on this evidence; the message names the exact recipe and job.</summary>
    public static string Unconfirmed(string recipeName, uint recipeId, uint expectedJob, uint actualJob)
    {
        var expected = ClassJobs.Abbreviation(expectedJob);
        if (actualJob == 0 || actualJob == expectedJob)
            return L($"Couldn't confirm that synthesis started for {recipeName} (recipe {recipeId}, {expected}). Check the selected ingredients and crafting log before resuming.");
        var actual = ClassJobs.Abbreviation(actualJob);
        return L($"Couldn't confirm that synthesis started for {recipeName} (recipe {recipeId}): expected {expected}, equipped {actual}. Check the gearset and selected ingredients before resuming.");
    }

    /// <param name="heldElsewhere">Items reserved for another activity: a recipe using one is checked too.</param>
    public static bool CheckSelection(bool requireHq, bool handIn, IReadOnlyList<Ingredient> ingredients,
        IReadOnlyDictionary<uint, int>? reservedHq, IReadOnlySet<uint>? heldElsewhere = null)
        => requireHq || handIn || reservedHq != null && ingredients.Any(i => reservedHq.GetValueOrDefault(i.ItemId) > 0)
           || heldElsewhere is { Count: > 0 } && ingredients.Any(i => heldElsewhere.Contains(i.ItemId));

    /// <summary>One click in the open recipe. Available counts already exclude reserved ingredients.</summary>
    public static IngredientPick Pick(int amount, (int Nq, int Hq) selected, (int Nq, int Hq) available, bool hqFirst)
    {
        // The log can retain a selection whose last copy went into the previous craft.
        if (selected.Nq + selected.Hq >= amount)
        {
            if (selected.Nq > available.Nq) return IngredientPick.SwapToHq;
            if (selected.Hq > available.Hq) return IngredientPick.SwapToNq;
            return hqFirst && selected.Nq > 0 && selected.Hq < available.Hq ? IngredientPick.UpgradeHq : IngredientPick.Ready;
        }
        var hq = hqFirst ? selected.Hq < available.Hq : selected.Nq >= available.Nq;
        return hq ? IngredientPick.Hq : IngredientPick.Nq;
    }

    public static int? PlannedHq(int amount, int availableHq, bool requireHq) =>
        requireHq ? System.Math.Min(amount, availableHq) : null;

    public static CraftStart IngredientPlan(IReadOnlyList<int>? planned, int[]? available, int replans, bool selectionChanged = false)
    {
        var stale = available != null && (planned == null || !available.SequenceEqual(planned));
        if (!stale && !selectionChanged) return CraftStart.Click;
        if (replans >= 2) return CraftStart.Stop;
        return stale ? CraftStart.Solve : CraftStart.Reselect;
    }

    public static bool IngredientsFit(int amount, (int Nq, int Hq) selected, (int Nq, int Hq) available, int? plannedHq = null) =>
        selected.Nq + selected.Hq == amount && selected.Nq <= available.Nq && selected.Hq <= available.Hq
        && (plannedHq == null || selected.Hq == plannedHq);

    public static CraftStart Decide(RaphaelRequest? plan, int[] stats, bool mayRenew, int replans, bool servingDue = false)
    {
        if (!servingDue && (plan == null || (stats[0], stats[1], stats[2]) == (plan.Craftsmanship, plan.Control, plan.Cp))) return CraftStart.Click;
        if (stats[0] <= 0 || replans >= 2) return CraftStart.Stop;
        return mayRenew ? CraftStart.CheckConsumables : CraftStart.Solve;
    }
}
