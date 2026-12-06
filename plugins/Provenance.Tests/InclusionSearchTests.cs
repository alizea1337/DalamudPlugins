using System.Collections.Generic;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The scrip exchange (inclusion shop) takes a page and a subpage number without checking either, and draws whatever
/// memory the number points at: a number past the real list crashed the game (tester, 0.36.0, Rowena's representative).
/// Every number the search sends must come from what the live window lists.
/// </summary>
public class InclusionSearchTests
{
    // Rowena's representative, purple scrips: 12 pages, "Gathering Supplies" (category 36) last; its four subpages are
    // Bait/Miscellany, Materials, Folklore Items (the tomes, subpage 3) and Materia.
    private const uint Shop = 3801092, GatheringSupplies = 36, Tank = 25;
    private static readonly InclusionTarget Tomes = new(Shop, GatheringSupplies, 3);
    private static readonly uint[] AllPages = [25, 26, 27, 29, 28, 31, 30, 32, 33, 34, 35, 36];

    private static InclusionShopView View(int page = 0, int tab = 0, uint[]? pages = null, int[]? tabs = null, bool ready = true, uint shop = Shop, int rows = 27, int dropdown = -1, bool listShown = true)
        => new(ready, shop, page, tab, pages ?? AllPages, tabs ?? [1, 2, 3, 4], rows, dropdown, listShown);

    [Fact]
    public void ItPicksThePageAndTheSubpageTheWindowListsForTheTomes()
    {
        var search = new InclusionSearch(Tomes);
        Assert.Equal(new InclusionMove(InclusionAction.SelectCategory, 11), Strip(search.Next(View(page: 0))));
        Assert.Equal(new InclusionMove(InclusionAction.SelectTab, 3), Strip(search.Next(View(page: 11))));
        Assert.Equal(new InclusionMove(InclusionAction.ReadRows, 3), Strip(search.Next(View(page: 11, tab: 3))));
    }

    [Fact]
    public void HiddenPagesShiftTheDropdownSoThePageIsFoundByItsCategoryNotTheSheetPosition()
    {
        // The game leaves out pages with nothing on them: here the four combat pages before it, so "Gathering Supplies"
        // is the eighth entry, not the twelfth. Sending the sheet's 11 landed on the first page ("Tank").
        uint[] listed = [32, 33, 34, 35, 36, 25, 26, 27];
        var search = new InclusionSearch(Tomes);
        Assert.Equal(new InclusionMove(InclusionAction.SelectCategory, 4), Strip(search.Next(View(pages: listed))));
    }

    [Fact]
    public void EmptySubpagesHaveNoTabSoTheSubpageIsFoundByWhatEachTabShows()
    {
        // "Materials" is empty and left out: the tomes are on the second tab.
        var search = new InclusionSearch(Tomes);
        search.Next(View());
        Assert.Equal(new InclusionMove(InclusionAction.SelectTab, 2), Strip(search.Next(View(page: 11, tabs: [1, 3, 4]))));
    }

    [Fact]
    public void WhenTheTomesAreNotOnTheirTabEveryOtherRealTabIsLookedAtOnceThenItGivesUp()
    {
        var search = new InclusionSearch(Tomes);
        var sent = new List<int>();
        var tab = 0;
        search.Next(View());
        for (var i = 0; i < 20; i++)
        {
            var move = search.Next(View(page: 11, tab: tab));
            if (move.Action == InclusionAction.SelectTab) { sent.Add(move.Value); tab = move.Value; continue; }
            if (move.Action == InclusionAction.ReadRows) { search.NotOnThisTab(); continue; }
            Assert.Equal(InclusionAction.Fail, move.Action);
            break;
        }
        Assert.Equal([3, 1, 2, 4], sent);
    }

    [Fact]
    public void NoNumberOutsideTheListedPagesAndTabsIsEverSent()
    {
        // The crash: the window had switched to "Tank" (nine subpages) and the old code sent subpages 4 to 12 blindly.
        uint[][] pageLists = [AllPages, [Tank], [32, 33, 34, 35, 36], []];
        int[][] tabLists = [[1, 2, 3, 4], [1, 2, 3, 4, 5, 6, 7, 8, 9], [3], [2, 4], []];
        foreach (var pages in pageLists)
        foreach (var tabs in tabLists)
        {
            var search = new InclusionSearch(Tomes);
            var page = -1;
            var tab = 0;
            for (var i = 0; i < 30; i++)
            {
                var move = search.Next(View(page: page, tab: tab, pages: pages, tabs: tabs));
                if (move.Action == InclusionAction.SelectCategory) { Assert.InRange(move.Value, 0, pages.Length - 1); page = move.Value; }
                else if (move.Action == InclusionAction.SelectTab) { Assert.InRange(move.Value, 1, tabs.Length); tab = move.Value; }
                else if (move.Action == InclusionAction.ReadRows) search.NotOnThisTab();
                else break;
            }
        }
    }

    [Fact]
    public void APageTheWindowDoesNotListIsAReasonToStopNotToGuess()
    {
        var search = new InclusionSearch(Tomes);
        var move = search.Next(View(pages: [25, 26, 27]));
        Assert.Equal(InclusionAction.Fail, move.Action);
        Assert.Contains("36", move.Why);
    }

    [Fact]
    public void ItWaitsUntilTheShopIsReadyAndStopsAtADifferentShop()
    {
        var search = new InclusionSearch(Tomes);
        Assert.Equal(InclusionAction.Wait, search.Next(null).Action);
        Assert.Equal(InclusionAction.Wait, search.Next(View(ready: false)).Action);
        Assert.Equal(InclusionAction.Fail, search.Next(View(shop: 3801090)).Action);
    }

    [Fact]
    public void APageOrTabThatDoesNotStickAfterSendingStopsTheSearch()
    {
        var search = new InclusionSearch(Tomes);
        search.Next(View());
        Assert.Equal(InclusionAction.Fail, search.Next(View(page: 0)).Action);

        var tabs = new InclusionSearch(Tomes);
        tabs.Next(View());
        tabs.Next(View(page: 11));
        Assert.Equal(InclusionAction.Fail, tabs.Next(View(page: 11, tab: 1)).Action);
    }

    [Fact]
    public void ARowIsBoughtOnlyWhenItsIndexIsAmongTheTabsRows()
    {
        var view = View(page: 11, tab: 3, rows: 27);
        Assert.True(InclusionSearch.RowListed(view, 0));
        Assert.True(InclusionSearch.RowListed(view, 26));
        Assert.False(InclusionSearch.RowListed(view, 27));
        Assert.False(InclusionSearch.RowListed(view, -1));
        Assert.False(InclusionSearch.RowListed(View(page: 11, tab: 0), 0));
        Assert.False(InclusionSearch.RowListed(null, 0));
    }

    [Fact]
    public void APageListThatRepeatsAnEntryOrDisagreesWithTheDropdownIsNotTrusted()
    {
        // A wrong count lets old slots of the game's page list through; they repeat (zeros: the first page).
        Assert.Equal(InclusionAction.Fail, new InclusionSearch(Tomes).Next(View(pages: [32, 33, 36, 25, 25, 25])).Action);
        Assert.Equal(InclusionAction.Fail, new InclusionSearch(Tomes).Next(View(dropdown: 10)).Action);
        Assert.Equal(InclusionAction.SelectCategory, new InclusionSearch(Tomes).Next(View(dropdown: 12)).Action);
        Assert.Equal(InclusionAction.SelectCategory, new InclusionSearch(Tomes).Next(View(dropdown: -1)).Action);
    }

    [Fact]
    public void AfterABuyTheShopMayStartAgainOnItsFirstPageWithoutThatStoppingTheNextRound()
    {
        var search = new InclusionSearch(Tomes);
        search.Next(View());
        search.Next(View(page: 11));
        Assert.Equal(InclusionAction.ReadRows, search.Next(View(page: 11, tab: 3)).Action);
        search.Bought();
        Assert.Equal(new InclusionMove(InclusionAction.SelectCategory, 11), Strip(search.Next(View(page: 0, tab: 0))));
        Assert.Equal(new InclusionMove(InclusionAction.SelectTab, 3), Strip(search.Next(View(page: 11, tab: 0))));
        // Unchanged after the buy: straight back to the rows.
        search.Next(View(page: 11, tab: 3));
        search.Bought();
        Assert.Equal(InclusionAction.ReadRows, search.Next(View(page: 11, tab: 3)).Action);
    }

    [Fact]
    public void TheNextThingInTheSameVisitUsesThePageAndTabStillShownWithoutSendingThemAgain()
    {
        // 0.37.1 report: every tome was its own visit. The next tome of the same window starts from what is shown.
        var next = InclusionSearch.InSameVisit(Tomes);
        Assert.Equal(InclusionAction.ReadRows, next.Next(View(page: 11, tab: 3)).Action);
    }

    [Fact]
    public void TheNextThingInTheSameVisitStillPicksItsPageAndTabFromWhatTheWindowLists()
    {
        // Another subpage of the same page: only the tab is sent.
        var otherTab = InclusionSearch.InSameVisit(Tomes with { SubPage = 2 });
        Assert.Equal(new InclusionMove(InclusionAction.SelectTab, 2), Strip(otherTab.Next(View(page: 11, tab: 3))));
        // Another page: the page is sent, then its tab.
        var otherPage = InclusionSearch.InSameVisit(new InclusionTarget(Shop, Tank, 1));
        Assert.Equal(new InclusionMove(InclusionAction.SelectCategory, 0), Strip(otherPage.Next(View(page: 11, tab: 3))));
        Assert.Equal(new InclusionMove(InclusionAction.SelectTab, 1), Strip(otherPage.Next(View(page: 0, tab: 3))));
        // The window started again on its first page after the buy: the page is sent anew.
        var reset = InclusionSearch.InSameVisit(Tomes);
        Assert.Equal(new InclusionMove(InclusionAction.SelectCategory, 11), Strip(reset.Next(View(page: 0, tab: 0))));
        // A list that doesn't show the tab's entries yet is waited for, as on a fresh visit.
        Assert.Equal(InclusionAction.Wait, InclusionSearch.InSameVisit(Tomes).Next(View(page: 11, tab: 3, listShown: false)).Action);
    }

    [Fact]
    public void SubpagesAlreadyLookedAtAreRememberedByWhatTheyShowNotByTheirPlace()
    {
        // Subpage 3 didn't hold the offer; then the first two subpages empty out and the tabs shift.
        var search = new InclusionSearch(Tomes);
        search.Next(View());
        search.Next(View(page: 11));
        Assert.Equal(InclusionAction.ReadRows, search.Next(View(page: 11, tab: 3)).Action);
        search.NotOnThisTab();
        Assert.Equal(new InclusionMove(InclusionAction.SelectTab, 2), Strip(search.Next(View(page: 11, tab: 3, tabs: [3, 4]))));
    }

    [Fact]
    public void APageWithASingleSubpageStillHasTabOneAndItIsSent()
    {
        // The game's list builder (2026.11.25) gives every non-empty subpage a tab and draws nothing while no tab is
        // selected, so a one-subpage page is tab 1; a page with no tab has nothing on it.
        var search = new InclusionSearch(Tomes with { SubPage = 1 });
        search.Next(View());
        Assert.Equal(new InclusionMove(InclusionAction.SelectTab, 1), Strip(search.Next(View(page: 11, tabs: [1]))));
        Assert.Equal(InclusionAction.ReadRows, search.Next(View(page: 11, tab: 1, tabs: [1])).Action);
        var none = new InclusionSearch(Tomes);
        none.Next(View());
        Assert.Equal(InclusionAction.Fail, none.Next(View(page: 11, tabs: [])).Action);
    }

    // Tome of Geological Folklore - Coerthas: 125 Purple Gatherers' Scrips (33914), one per purchase, and it doesn't stack.
    private const uint Tome = 12238, Scrip = 33914;
    private static InclusionRow Row(int position, uint item = Tome, uint shown = 0, int? entry = null, int? mapped = null, uint? entryItem = null, uint entryUnits = 1, uint costs = 1, uint currency = Scrip, uint price = 125, uint? entryPrice = null)
        => new(position, entry ?? position, item, shown, costs, currency, price, mapped ?? entry ?? position, entryItem ?? item, entryUnits, entryPrice ?? price);

    [Fact]
    public void AnItemThatDoesNotStackShowsNoPackSizeAndIsStillFound()
    {
        // 0.36.1: the game leaves the pack size at 0 for things that don't stack (the tomes), so no tome row ever matched.
        Assert.Equal(2, InclusionSearch.PickRow([Row(0, item: 12239), Row(1, item: 12240), Row(2)], Tome, 1, Scrip, 125));
        Assert.Equal(0, InclusionSearch.PickRow([Row(0, shown: 1)], Tome, 1, Scrip, 125));
        // A pack of five shows its five.
        Assert.Equal(0, InclusionSearch.PickRow([Row(0, shown: 5, entryUnits: 5)], Tome, 5, Scrip, 125));
        Assert.Null(InclusionSearch.PickRow([Row(0, shown: 0, entryUnits: 5)], Tome, 1, Scrip, 125));
    }

    [Fact]
    public void ARowIsTakenOnlyWhenTheShopsOwnEntryBehindItIsTheOffer()
    {
        // The buy callback picks the shop's entry through its row-to-entry map: the row, the map and the entry must agree.
        Assert.Null(InclusionSearch.PickRow([Row(0, entryItem: 4545)], Tome, 1, Scrip, 125)); // the list belongs to another page
        Assert.Null(InclusionSearch.PickRow([Row(0, mapped: 3)], Tome, 1, Scrip, 125));
        Assert.Null(InclusionSearch.PickRow([Row(2, entry: 3)], Tome, 1, Scrip, 125)); // a row before it was filtered out
        Assert.Null(InclusionSearch.PickRow([Row(0, entryPrice: 250)], Tome, 1, Scrip, 125));
        Assert.Null(InclusionSearch.PickRow([Row(0, entryUnits: 2)], Tome, 1, Scrip, 125));
    }

    [Fact]
    public void TheRowMustCostExactlyTheOfferAndBeTheOnlyOne()
    {
        Assert.Null(InclusionSearch.PickRow([Row(0, price: 250)], Tome, 1, Scrip, 125));
        Assert.Null(InclusionSearch.PickRow([Row(0, currency: 33913)], Tome, 1, Scrip, 125));
        Assert.Null(InclusionSearch.PickRow([Row(0, costs: 2)], Tome, 1, Scrip, 125));
        Assert.Null(InclusionSearch.PickRow([Row(0), Row(1)], Tome, 1, Scrip, 125));
        Assert.Null(InclusionSearch.PickRow([], Tome, 1, Scrip, 125));
    }

    [Fact]
    public void TheWindowsListMustBelongToTheSelectedTabBeforeItsRowsAreRead()
    {
        var search = new InclusionSearch(Tomes);
        search.Next(View());
        search.Next(View(page: 11));
        // The tab is selected in the shop but the window still lists another page's rows: wait, don't search them.
        Assert.Equal(InclusionAction.Wait, search.Next(View(page: 11, tab: 3, listShown: false)).Action);
        Assert.Equal(InclusionAction.ReadRows, search.Next(View(page: 11, tab: 3)).Action);
    }

    [Fact]
    public void TheListAgreesWithTheTabOnlyWhenEveryRowShowsTheEntryBehindIt()
    {
        Assert.True(InclusionSearch.ListAgrees([Row(0, item: 12239), Row(1, item: 12240), Row(2)]));
        Assert.True(InclusionSearch.ListAgrees([]));
        // Rows left over from "Tank": their items aren't the entries of the selected subpage.
        Assert.False(InclusionSearch.ListAgrees([Row(0, item: 4545, entryItem: Tome), Row(1)]));
        Assert.False(InclusionSearch.ListAgrees([Row(0), Row(1, mapped: 5)]));
        Assert.False(InclusionSearch.ListAgrees([Row(0, entry: -1)]));
        // An entry with two rewards fills two rows that point at it; it can't be checked by item, the map still holds.
        Assert.True(InclusionSearch.ListAgrees([Row(0, item: 100, entry: 0, entryItem: 0), Row(1, item: 101, entry: 0, entryItem: 0), Row(2, entry: 1)]));
    }

    [Fact]
    public void ATabWhoseListNeverAgreesIsGivenUpAfterTenWaitsWithAReason()
    {
        var search = new InclusionSearch(Tomes);
        search.Next(View());
        search.Next(View(page: 11));
        for (var i = 1; i < 10; i++)
        {
            Assert.Equal(InclusionAction.Wait, search.Next(View(page: 11, tab: 3, listShown: false)).Action);
            Assert.Equal(i, search.ListWaits);
        }
        var move = search.Next(View(page: 11, tab: 3, listShown: false));
        Assert.Equal(new InclusionMove(InclusionAction.SelectTab, 1), Strip(move));
        Assert.Contains("never listed", move.Why);
    }

    private static InclusionMove Strip(InclusionMove move) => move with { Why = "" };
}
