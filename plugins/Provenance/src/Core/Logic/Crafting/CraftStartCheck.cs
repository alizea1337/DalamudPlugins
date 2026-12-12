using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Crafting;

public enum CraftStart { Click, CheckConsumables, Solve, Stop }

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

    public static bool CheckSelection(bool requireHq, bool handIn, IReadOnlyList<Ingredient> ingredients,
        IReadOnlyDictionary<uint, int>? reservedHq)
        => requireHq || handIn || reservedHq != null && ingredients.Any(i => reservedHq.GetValueOrDefault(i.ItemId) > 0);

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
