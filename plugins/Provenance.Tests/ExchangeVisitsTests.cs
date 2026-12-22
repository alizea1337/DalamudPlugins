using System.Linq;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// 0.37.1 report: eleven folklore tomes at Rowena's representative were eleven visits, the exchange closed and opened
/// again after every tome. Everything bought in one exchange window is now bought in one visit, page by page.
/// </summary>
public sealed class ExchangeVisitsTests
{
    // Rowena's representative in Foundation (purple scrips) and the Agora merchant in Old Sharlayan.
    private const uint Rowena = 1012301, Foundation = 418, RowenaShop = 3801091;
    private const uint Agora = 1037301, Sharlayan = 962, AgoraShop = 3801102;
    private const uint Tomes = 24, Materials = 25;

    private static ExchangeStop AtRowena(uint category = Tomes, int subPage = 3, uint special = 1770001)
        => new(Rowena, Foundation, RowenaShop, special, category, subPage);

    private static ExchangeStop AtAgora(int subPage = 3) => new(Agora, Sharlayan, AgoraShop, 1770100, 85, subPage);

    private static ExchangeStop PlainWindow(uint special) => new(Rowena, Foundation, 0, special, 0, 0);

    [Fact]
    public void Things_from_one_exchange_window_are_bought_one_after_another_grouped_by_page_and_subpage_in_the_order_they_first_appear()
    {
        (string Name, ExchangeStop Stop)[] list =
        [
            ("tome A", AtRowena()), ("scrip material", AtRowena(Materials, 2)), ("tome Sharlayan", AtAgora()),
            ("tome B", AtRowena()), ("material at Sharlayan", AtAgora(1)), ("tome C", AtRowena()), ("tome Sharlayan 2", AtAgora()),
        ];
        var arranged = ExchangeVisits.Arrange(list, o => o.Stop).Select(o => o.Name).ToArray();
        Assert.Equal(new[]
        {
            "tome A", "tome B", "tome C", "scrip material",
            "tome Sharlayan", "tome Sharlayan 2", "material at Sharlayan",
        }, arranged);
    }

    [Fact]
    public void A_list_with_one_vendor_keeps_its_order_when_everything_is_on_one_subpage()
    {
        var list = new uint[] { 12238, 12239, 12240, 17838, 17839, 12698 }.Select(id => (Id: id, Stop: AtRowena())).ToArray();
        Assert.Equal(list.Select(o => o.Id), ExchangeVisits.Arrange(list, o => o.Stop).Select(o => o.Id));
    }

    [Fact]
    public void The_window_stays_open_between_things_from_the_same_scrip_exchange_even_on_another_page()
    {
        Assert.True(AtRowena().SameWindow(AtRowena(special: 1770002)));
        Assert.True(AtRowena().SameWindow(AtRowena(Materials, 2)));
    }

    [Fact]
    public void Another_vendor_another_area_or_another_exchange_of_the_same_vendor_needs_a_new_visit()
    {
        Assert.False(AtRowena().SameWindow(AtAgora()));
        Assert.False(AtRowena().SameWindow(AtRowena() with { TerritoryId = Sharlayan }));
        Assert.False(AtRowena().SameWindow(AtRowena() with { InclusionShopId = 3801092 }));
        // A plain exchange window shows one shop: another one of the same vendor is opened through the menu again.
        Assert.True(PlainWindow(1770200).SameWindow(PlainWindow(1770200)));
        Assert.False(PlainWindow(1770200).SameWindow(PlainWindow(1770201)));
        Assert.False(PlainWindow(1770200).SameWindow(AtRowena(special: 1770200)));
        Assert.False(AtRowena(special: 1770200).SameWindow(PlainWindow(1770200)));
    }

    [Fact]
    public void The_window_stays_open_only_when_another_thing_from_it_comes_next()
    {
        Assert.True(ExchangeVisits.StaysOpen(singleExchange: false, AtRowena(), AtRowena(Materials, 2)));
        Assert.False(ExchangeVisits.StaysOpen(singleExchange: false, AtRowena(), null));
        Assert.False(ExchangeVisits.StaysOpen(singleExchange: false, AtRowena(), AtAgora()));
    }

    [Fact]
    public void An_expedition_exchange_closes_after_every_trade_so_its_owner_can_settle_it()
    {
        Assert.False(ExchangeVisits.StaysOpen(singleExchange: true, AtRowena(), AtRowena()));
        Assert.False(ExchangeVisits.ReopensClosedWindow(singleExchange: true));
        Assert.True(ExchangeVisits.ReopensClosedWindow(singleExchange: false));
    }

    [Fact]
    public void A_pause_holds_before_the_trip_to_another_exchange_and_never_between_the_windows_of_one()
    {
        Assert.True(ExchangeVisits.HoldsBefore(pauseRequested: true, AtRowena(), AtAgora()));
        Assert.False(ExchangeVisits.HoldsBefore(pauseRequested: false, AtRowena(), AtAgora()));
        Assert.False(ExchangeVisits.HoldsBefore(pauseRequested: true, AtRowena(), PlainWindow(1770001)));
    }

    [Fact]
    public void After_a_pause_only_what_the_player_did_not_buy_or_learn_meanwhile_is_still_bought()
    {
        Assert.Equal(40, ExchangeVisits.LeftAfterPause(40, heldAtPause: 12, heldNow: 12, learned: false));
        Assert.Equal(25, ExchangeVisits.LeftAfterPause(40, heldAtPause: 12, heldNow: 27, learned: false));
        Assert.Equal(0, ExchangeVisits.LeftAfterPause(1, heldAtPause: 0, heldNow: 3, learned: false));
        // Bought and read: the book isn't in the bags any more.
        Assert.Equal(0, ExchangeVisits.LeftAfterPause(1, heldAtPause: 0, heldNow: 0, learned: true));
        // Used up or sold meanwhile: no more is bought than was asked for.
        Assert.Equal(40, ExchangeVisits.LeftAfterPause(40, heldAtPause: 12, heldNow: 2, learned: false));
    }
}
