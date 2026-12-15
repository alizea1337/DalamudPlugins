using System.Linq;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>The line under a page's "Use food and medicine" setting: what's picked for crafting and how many are in the bags.</summary>
internal static class ConsumablesNote
{
    /// <summary>"Picked on the Character page: Rroneek Steak, 12 in your bags; …", or where to pick them.</summary>
    public static string CraftingLine(CoreContext core)
    {
        var (food, medicine) = core.Config.Consumables.For(Discipline.Hand);
        if (food.ItemId == 0 && medicine.ItemId == 0 || core.Plans.Catalog is not { } catalog)
            return L("No crafting food or medicine is picked yet: pick them on the Character page.");
        var parts = new[] { food, medicine }.Where(c => c.ItemId != 0)
            .Select(c => Reservations.Free(core.Config, c.ItemId) is var n and > 0 ? L($"{catalog.ItemName(c.ItemId)}, {n} in your bags") : L($"{catalog.ItemName(c.ItemId)}, none in your bags"));
        return L($"Picked on the Character page: {string.Join("; ", parts)}.");
    }
}
