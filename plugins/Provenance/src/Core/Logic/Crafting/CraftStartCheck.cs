namespace Provenance.Core.Logic.Crafting;

public enum CraftStart { Click, CheckConsumables, Solve, Stop }

internal static class CraftStartCheck
{
    public static bool IngredientsFit(int amount, (int Nq, int Hq) selected, (int Nq, int Hq) available) =>
        selected.Nq + selected.Hq == amount && selected.Nq <= available.Nq && selected.Hq <= available.Hq;

    public static CraftStart Decide(RaphaelRequest? plan, int[] stats, bool mayRenew, int replans, bool servingDue = false)
    {
        if (!servingDue && (plan == null || (stats[0], stats[1], stats[2]) == (plan.Craftsmanship, plan.Control, plan.Cp))) return CraftStart.Click;
        if (stats[0] <= 0 || replans >= 2) return CraftStart.Stop;
        return mayRenew ? CraftStart.CheckConsumables : CraftStart.Solve;
    }
}
