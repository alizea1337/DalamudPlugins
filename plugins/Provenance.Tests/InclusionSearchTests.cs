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

    private static InclusionShopView View(int page = 0, int tab = 0, uint[]? pages = null, int[]? tabs = null, bool ready = true, uint shop = Shop, int rows = 27, int dropdown = -1)
        => new(ready, shop, page, tab, pages ?? AllPages, tabs ?? [1, 2, 3, 4], rows, dropdown);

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

    private static InclusionMove Strip(InclusionMove move) => move with { Why = "" };
}
