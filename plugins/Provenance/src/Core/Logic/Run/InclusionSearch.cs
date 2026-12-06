using System.Collections.Generic;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// What the live scrip exchange (inclusion shop) lists, read from its agent.
/// </summary>
/// <param name="Ready">The shop has finished building its lists.</param>
/// <param name="SelectedCategory">The dropdown entry shown (0-based), or -1 when it is not one of <paramref name="Categories"/>.</param>
/// <param name="SelectedTab">The subpage tab shown (1-based; 0 when none is).</param>
/// <param name="Categories">The InclusionShopCategory row of each dropdown entry, in dropdown order. The game leaves out
/// pages with nothing on them, so an entry's place can differ from its place in the sheet.</param>
/// <param name="Tabs">For each subpage tab (tab n at index n - 1) of the selected page, the sheet's subpage it shows
/// (1-based, like <c>ExchangeOffer.SubPage</c>). Empty subpages get no tab.</param>
/// <param name="Rows">How many rows the selected tab holds.</param>
internal sealed record InclusionShopView(bool Ready, uint ShopId, int SelectedCategory, int SelectedTab,
    IReadOnlyList<uint> Categories, IReadOnlyList<int> Tabs, int Rows);

/// <summary>Where the wanted offer sits according to the game data: the shop, the page's category row and the subpage.</summary>
internal readonly record struct InclusionTarget(uint ShopId, uint CategoryId, int SubPage);

internal enum InclusionAction { Wait, SelectCategory, SelectTab, ReadRows, Fail }

/// <param name="Value">The dropdown entry (0-based) for <see cref="InclusionAction.SelectCategory"/>, the tab (1-based)
/// for <see cref="InclusionAction.SelectTab"/> and <see cref="InclusionAction.ReadRows"/>.</param>
/// <param name="Why">For the debug log.</param>
internal readonly record struct InclusionMove(InclusionAction Action, int Value = 0, string Why = "");

/// <summary>
/// Finds the page and subpage of one offer in a live scrip exchange. The game takes the page and tab numbers it is
/// sent without checking them and draws whatever memory they point at (a number past the list crashed the game), so
/// every number sent comes from what the window lists right now, each tab is looked at once, and anything unexpected
/// stops the search with a reason. One search covers one visit to the window.
/// </summary>
internal sealed class InclusionSearch(InclusionTarget target)
{
    private int categorySent = -1;
    private int tabSent;
    private readonly HashSet<int> searched = new();

    public InclusionTarget Target => target;

    public InclusionMove Next(InclusionShopView? view)
    {
        if (view is not { Ready: true }) return new(InclusionAction.Wait, Why: "the exchange is still building its lists");
        if (view.ShopId != target.ShopId) return Fail($"exchange {view.ShopId} is open, expected {target.ShopId}");
        var page = IndexOf(view.Categories, target.CategoryId);
        if (page < 0) return Fail($"category {target.CategoryId} is not among the {view.Categories.Count} pages the window lists ({string.Join(", ", view.Categories)})");
        if (categorySent != page)
        {
            categorySent = page;
            tabSent = 0;
            return new(InclusionAction.SelectCategory, page, $"category {target.CategoryId} is entry {page + 1} of {view.Categories.Count}");
        }
        if (view.SelectedCategory != page) return Fail($"the window shows entry {view.SelectedCategory + 1} after entry {page + 1} was sent");

        if (view.Tabs.Count == 0) return Fail($"category {target.CategoryId} lists no subpage with anything on it");
        var wanted = IndexOf(view.Tabs, target.SubPage) + 1;
        var tab = wanted > 0 && !searched.Contains(wanted) ? wanted : 0;
        for (var t = 1; tab == 0 && t <= view.Tabs.Count; t++)
            if (!searched.Contains(t)) tab = t;
        if (tab == 0) return Fail($"looked at all {view.Tabs.Count} subpage tabs of category {target.CategoryId}");
        if (view.SelectedTab == tab) return new(InclusionAction.ReadRows, tab, $"tab {tab} shows subpage {view.Tabs[tab - 1]}");
        if (tabSent == tab) return Fail($"the window shows tab {view.SelectedTab} after tab {tab} was sent");
        tabSent = tab;
        return new(InclusionAction.SelectTab, tab, tab == wanted
            ? $"subpage {target.SubPage} is tab {tab} of {view.Tabs.Count}"
            : $"subpage {target.SubPage} {(wanted > 0 ? "did not hold the offer" : "is not listed")}; looking at tab {tab} of {view.Tabs.Count} (subpage {view.Tabs[tab - 1]})");
    }

    /// <summary>The offer was not among the rows of this tab: the next call moves on to a tab not looked at yet.</summary>
    public void NotOnThisTab(int tab) => searched.Add(tab);

    /// <summary>A row index may be sent only when the selected tab holds that many rows.</summary>
    public static bool RowListed(InclusionShopView? view, int index)
        => view is { Ready: true, SelectedTab: > 0 } && index >= 0 && index < view.Rows;

    private static InclusionMove Fail(string why) => new(InclusionAction.Fail, Why: why);

    private static int IndexOf(IReadOnlyList<uint> list, uint value)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == value) return i;
        return -1;
    }

    private static int IndexOf(IReadOnlyList<int> list, int value)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == value) return i;
        return -1;
    }
}
