using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Relics.Logic;

internal static class LegacyCounter
{
    internal const uint Inclusion = 3801094, ScripCategory = 50;

    internal static bool ValidPages(InclusionShopView view) =>
        view.Ready && view.ShopId == Inclusion && view.Categories.Contains(ScripCategory)
        && view.Categories.Distinct().Count() == view.Categories.Count && view.Tabs.Distinct().Count() == view.Tabs.Count
        && (view.DropdownEntries < 0 || view.DropdownEntries == view.Categories.Count);

    internal static bool Matches(RelicPurchase offer, InclusionShopView? view, IReadOnlyList<InclusionRow>? rows) =>
        view is { ListShown: true, SelectedTab: > 0 } && ValidPages(view)
        && view.SelectedCategory >= 0 && view.SelectedCategory < view.Categories.Count
        && view.Categories[view.SelectedCategory] == ScripCategory && view.SelectedTab <= view.Tabs.Count
        && view.Tabs[view.SelectedTab - 1] == offer.Category && InclusionSearch.RowListed(view, offer.Row)
        && rows != null && InclusionSearch.PickRow(rows, offer.Item, 1, offer.Currency, (uint)offer.Cost) == offer.Row
        && rows.Any(r => r.Position == offer.Row && r.EntryCurrency == offer.Currency);

    internal static bool SealRow(string expected, string name, string price, int cost, int quantity) =>
        quantity == 1 && RelicExchange.Named(name, expected) && cost > 0
        && price.Replace(",", "").Replace(".", "").Replace(" ", "").Replace("\u00a0", "").Replace("\u202f", "")
            == cost.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
