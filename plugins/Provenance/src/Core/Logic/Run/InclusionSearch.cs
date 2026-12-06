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
/// <param name="Rows">How many rows the selected tab shows.</param>
/// <param name="DropdownEntries">How many entries the window's page dropdown holds; -1 when it can't be read.</param>
/// <param name="ListShown">The window's list shows the selected tab's entries (see <see cref="InclusionSearch.ListAgrees"/>).</param>
internal sealed record InclusionShopView(bool Ready, uint ShopId, int SelectedCategory, int SelectedTab,
    IReadOnlyList<uint> Categories, IReadOnlyList<int> Tabs, int Rows, int DropdownEntries, bool ListShown);

/// <summary>
/// One row of the scrip exchange's list as the window shows it, with the shop's entry it stands for.
/// </summary>
/// <param name="Position">The row's place in the list: what the buy callback takes.</param>
/// <param name="Entry">The shop entry the row says it shows.</param>
/// <param name="ShownUnits">The pack size the row shows; the game leaves it at 0 for things that don't stack.</param>
/// <param name="Costs">How many different things the row costs.</param>
/// <param name="MappedEntry">The entry the shop's row-to-entry map gives for <paramref name="Position"/>.</param>
/// <param name="EntryItem">What that entry hands over (0 when it hands over more than one thing).</param>
/// <param name="EntryPrice">What that entry costs (0 when it costs more than one thing).</param>
/// <param name="EntryCurrency">What that entry costs, as the item the game data names (for the debug log only: the shop
/// stores scrips as a currency number the game resolves at run time).</param>
internal readonly record struct InclusionRow(int Position, int Entry, uint Item, uint ShownUnits, uint Costs, uint Currency, uint Price,
    int MappedEntry, uint EntryItem, uint EntryUnits, uint EntryPrice, uint EntryCurrency = 0);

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
    /// <summary>Subpages (by number, not tab place: tabs shift when a subpage empties) that didn't hold the offer.</summary>
    private readonly HashSet<int> searched = new();
    private int lastRead;
    /// <summary>Set by a purchase: the page and tab still shown are taken as they are instead of being sent again.</summary>
    private bool keepShown;
    /// <summary>Waits per subpage for the window's list to show the selected tab.</summary>
    private readonly Dictionary<int, int> listWaits = new();
    private int waitingOn;
    /// <summary>A tab whose list hasn't agreed after this many looks (0.3 s apart) is given up.</summary>
    private const int MaxListWaits = 10;

    public InclusionTarget Target => target;

    /// <summary>
    /// The search for the next offer bought in a window that stays open: the page and tab the window still shows are
    /// taken as they are when they are this offer's, and anything else is picked from what the window lists, as always.
    /// </summary>
    public static InclusionSearch InSameVisit(InclusionTarget target) => new(target) { keepShown = true };

    public InclusionMove Next(InclusionShopView? view)
    {
        if (view is not { Ready: true }) return new(InclusionAction.Wait, Why: "the exchange is still building its lists");
        if (view.ShopId != target.ShopId) return Fail($"exchange {view.ShopId} is open, expected {target.ShopId}");
        // A wrong count would let old slots of the game's page list through; those repeat (zeros: the first page).
        if (new HashSet<uint>(view.Categories).Count != view.Categories.Count) return Fail($"the page list repeats an entry ({string.Join(", ", view.Categories)})");
        if (view.DropdownEntries >= 0 && view.DropdownEntries != view.Categories.Count)
            return Fail($"the page list has {view.Categories.Count} entries, the dropdown {view.DropdownEntries}");
        var page = IndexOf(view.Categories, target.CategoryId);
        if (page < 0) return Fail($"category {target.CategoryId} is not among the {view.Categories.Count} pages the window lists ({string.Join(", ", view.Categories)})");
        if (categorySent != page && keepShown && view.SelectedCategory == page) categorySent = page;
        keepShown = false;
        if (categorySent != page)
        {
            categorySent = page;
            tabSent = 0;
            return new(InclusionAction.SelectCategory, page, $"category {target.CategoryId} is entry {page + 1} of {view.Categories.Count}");
        }
        if (view.SelectedCategory != page) return Fail($"the window shows entry {view.SelectedCategory + 1} after entry {page + 1} was sent");

        if (view.Tabs.Count == 0) return Fail($"category {target.CategoryId} lists no subpage with anything on it");
        var wanted = IndexOf(view.Tabs, target.SubPage) + 1;
        var tab = wanted > 0 && !searched.Contains(target.SubPage) ? wanted : 0;
        for (var t = 1; tab == 0 && t <= view.Tabs.Count; t++)
            if (!searched.Contains(view.Tabs[t - 1])) tab = t;
        if (tab == 0) return Fail($"looked at all {view.Tabs.Count} subpage tabs of category {target.CategoryId}");
        if (view.SelectedTab == tab && !view.ListShown)
        {
            var sub = view.Tabs[tab - 1];
            waitingOn = sub;
            var waits = listWaits[sub] = listWaits.GetValueOrDefault(sub) + 1;
            if (waits < MaxListWaits) return new(InclusionAction.Wait, tab, $"the window doesn't list tab {tab}'s entries (subpage {sub}) yet");
            searched.Add(sub);
            var next = Next(view);
            return next with { Why = $"tab {tab} (subpage {sub}) never listed its entries after {waits} looks; {next.Why}" };
        }
        if (view.SelectedTab == tab) { lastRead = view.Tabs[tab - 1]; return new(InclusionAction.ReadRows, tab, $"tab {tab} shows subpage {view.Tabs[tab - 1]}"); }
        if (tabSent == tab) return Fail($"the window shows tab {view.SelectedTab} after tab {tab} was sent");
        tabSent = tab;
        return new(InclusionAction.SelectTab, tab, tab == wanted
            ? $"subpage {target.SubPage} is tab {tab} of {view.Tabs.Count}"
            : $"subpage {target.SubPage} {(wanted > 0 ? "did not hold the offer" : "is not listed")}; looking at tab {tab} of {view.Tabs.Count} (subpage {view.Tabs[tab - 1]})");
    }

    /// <summary>The offer was not among the rows last read: the next call moves on to a subpage not looked at yet.</summary>
    public void NotOnThisTab() => searched.Add(lastRead);

    /// <summary>A purchase went through; the shop may have started again on its first page, so page and tab are sent anew.</summary>
    public void Bought()
    {
        categorySent = -1;
        tabSent = 0;
        keepShown = true;
    }

    /// <summary>A row index may be sent only when the selected tab holds that many rows.</summary>
    public static bool RowListed(InclusionShopView? view, int index)
        => view is { Ready: true, SelectedTab: > 0 } && index >= 0 && index < view.Rows;

    /// <summary>
    /// The one row that sells exactly the offer, or null. The buy callback picks the shop's entry through its
    /// row-to-entry map, so the row, the map and the entry must agree; a row whose place differs from its entry (a row
    /// before it filtered out, or a second reward) is left alone rather than guessed at.
    /// </summary>
    public static int? PickRow(IReadOnlyList<InclusionRow> rows, uint item, uint units, uint currency, uint price)
    {
        int? match = null;
        foreach (var r in rows)
        {
            if (r.Item != item || r.EntryItem != item || r.EntryUnits != units || (r.ShownUnits != units && r.ShownUnits != 0)
                || r.Costs != 1 || r.Currency != currency || r.Price != price || r.EntryPrice != price
                || r.Position != r.Entry || r.MappedEntry != r.Entry) continue;
            if (match != null) return null;
            match = r.Position;
        }
        return match;
    }

    /// <summary>
    /// Whether the window's list shows the shop's selected subpage: every row points (through the shop's own map) at
    /// an entry of it and shows that entry's item. Rows left over from another page fail this.
    /// </summary>
    /// <summary>How often the search has waited for the list of the subpage it last waited on (1 on the first wait).</summary>
    public int ListWaits => listWaits.GetValueOrDefault(waitingOn);

    public static bool ListAgrees(IReadOnlyList<InclusionRow> rows)
    {
        foreach (var r in rows)
            if (r.Entry < 0 || r.MappedEntry != r.Entry || (r.EntryItem != 0 && r.Item != r.EntryItem && r.Item != r.EntryItem + 1_000_000)) return false;
        return true;
    }

    /// <summary>For the debug log: the rows that show <paramref name="item"/>, with the entry behind each.</summary>
    public static string Describe(IReadOnlyList<InclusionRow>? rows, uint item)
    {
        if (rows == null) return "the list couldn't be read";
        var shown = new List<string>();
        foreach (var r in rows)
            if (r.Item == item || r.EntryItem == item)
                shown.Add($"row {r.Position} (entry {r.Entry}, map {r.MappedEntry}): item {r.Item} pack {r.ShownUnits} for {r.Costs} cost(s) {r.Price} of {r.Currency}; entry item {r.EntryItem} x{r.EntryUnits} for {r.EntryPrice} of {r.EntryCurrency}");
        return shown.Count == 0 ? $"{rows.Count} rows, none for item {item}" : $"{rows.Count} rows; " + string.Join("; ", shown);
    }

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
