namespace Provenance.Modules.Deliveries.Logic;
using static Provenance.Core.Logic.Text.Loc;

/// <summary>Checks an achievement hand-in against the plan again when the client is ready to take the item.</summary>
public static class DeliveryTitleVisit
{
    public static string? Blocker(PlannedDelivery planned, bool selected, int? lifetime, int rank, int used, int remaining)
    {
        if (!selected) return L("this client was unticked.");
        if (planned.Client.TitleGoal is not { } title || lifetime is not >= 0)
            return L("the game hasn't confirmed this title's progress.");
        if (lifetime >= title.Required) return L("the 150-delivery title is already earned.");
        if (rank != planned.Week.Rank || used < planned.Week.Used)
            return L("this client's requests or weekly allowances have changed.");
        if (remaining <= 0 || used >= planned.Client.PerWeek) return L("no deliveries left this week.");
        // A manual hand-in since planning uses part of this batch too, even before the next achievement reply.
        if (used - planned.Week.Used >= planned.Count) return L("this client's planned deliveries are already done.");
        return null;
    }
}
