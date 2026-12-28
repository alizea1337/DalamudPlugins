using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class ExchangePurchaseTests
{
    [Fact]
    public void Only_the_submitted_parent_row_reward_quantity_currency_and_price_can_be_confirmed_once()
    {
        var now = DateTime.UnixEpoch;
        var row = new ExchangeRow(ExchangeShop.Inclusion, 77, 12, 41, 1, 352, 25);
        var ticket = new ExchangePurchase(row, 3, 5, now);
        Assert.False(ticket.Matches(row with { Item = 42 }, 3, 91));
        Assert.False(ticket.Matches(row with { Units = 2 }, 3, 91));
        Assert.False(ticket.Matches(row, 2, 91));
        Assert.False(ticket.Matches(row with { Currency = 353 }, 3, 91));
        Assert.False(ticket.Matches(row with { Price = 26 }, 3, 91));
        Assert.False(ticket.Matches(row with { Parent = 78 }, 3, 91));
        Assert.False(ticket.Matches(row with { Index = 11 }, 3, 91));
        Assert.False(ticket.Matches(row with { Shop = ExchangeShop.Currency }, 3, 91));
        Assert.False(ticket.Matches(null, 3, 91));
        Assert.True(ticket.Matches(row, 3, 91));
        Assert.False(ticket.TryConfirm(now, sceneBusy: true, buttonReady: true));
        Assert.True(ticket.TryConfirm(now, sceneBusy: false, buttonReady: true));
        Assert.False(ticket.TryConfirm(now, sceneBusy: false, buttonReady: true));
        Assert.False(ticket.Matches(row, 3, 92));
        ticket.DialogClosed();
        Assert.False(ticket.Matches(row, 3, 91));
    }

    [Fact]
    public void An_exchange_whose_confirmation_went_away_unpressed_bought_nothing()
    {
        var row = new ExchangeRow(ExchangeShop.Inclusion, 77, 12, 41, 1, 352, 25);
        var ticket = new ExchangePurchase(row, 3, 5, DateTime.UnixEpoch);
        ticket.DialogClosed(); // not up yet
        Assert.False(ticket.Declined);
        Assert.True(ticket.Matches(row, 3, 91));
        Assert.False(ticket.Declined);
        // Gone by itself, or the player pressed its button: that takes the receipt, or its time limit, to tell.
        ticket.DialogClosed();
        Assert.False(ticket.Declined);

        var cancelled = new ExchangePurchase(row, 3, 5, DateTime.UnixEpoch);
        Assert.True(cancelled.Matches(row, 3, 91));
        cancelled.CancelPressed();
        Assert.False(cancelled.Declined);
        cancelled.DialogClosed();
        Assert.True(cancelled.Declined);

        var pressed = new ExchangePurchase(row, 3, 5, DateTime.UnixEpoch);
        Assert.True(pressed.Matches(row, 3, 91));
        Assert.True(pressed.TryConfirm(DateTime.UnixEpoch, sceneBusy: false, buttonReady: true));
        pressed.DialogClosed();
        Assert.False(pressed.Declined);
        Assert.True(pressed.Confirmed);
    }

    [Fact]
    public void A_confirmation_that_does_not_check_out_is_looked_at_again_for_one_second_then_left_alone()
    {
        var now = DateTime.UnixEpoch;
        var ticket = new ExchangePurchase(new ExchangeRow(ExchangeShop.Inclusion, 77, 0, 12238, 1, 33914, 125), 1, 0, now);
        Assert.True(ticket.MayRecheck(now.AddSeconds(0.4)));
        Assert.True(ticket.MayRecheck(now.AddSeconds(1.3)));
        Assert.False(ticket.MayRecheck(now.AddSeconds(1.41)));
    }

    [Fact]
    public void A_check_that_passes_starts_the_grace_again_for_a_later_failed_look()
    {
        var now = DateTime.UnixEpoch;
        var ticket = new ExchangePurchase(new ExchangeRow(ExchangeShop.Inclusion, 77, 0, 12238, 1, 33914, 125), 1, 0, now);
        Assert.True(ticket.MayRecheck(now));
        ticket.ChecksPassed();
        // The dialog closing after the click reads differently: a fresh second, not what was left of the first.
        Assert.True(ticket.MayRecheck(now.AddSeconds(5)));
        Assert.True(ticket.MayRecheck(now.AddSeconds(5.9)));
        Assert.False(ticket.MayRecheck(now.AddSeconds(6.1)));
    }

    [Fact]
    public void A_saved_receipt_ends_this_visit_even_if_the_balance_paid_for_only_part_of_the_order()
    {
        Assert.False(ExchangePurchase.VisitComplete(8, 0, 0, singleExchange: true));
        Assert.False(ExchangePurchase.VisitComplete(8, 2, 0, singleExchange: true));
        Assert.False(ExchangePurchase.VisitComplete(8, 8, 0, singleExchange: true));
        Assert.True(ExchangePurchase.VisitComplete(8, 2, 100, singleExchange: true));
        Assert.False(ExchangePurchase.VisitComplete(8, 2, 100, singleExchange: false));
        Assert.True(ExchangePurchase.VisitComplete(8, 8, 400, singleExchange: false));
    }

    [Fact]
    public void Partial_receipts_and_unrelated_bag_changes_cannot_complete_a_bulk_exchange()
    {
        var now = DateTime.UnixEpoch;
        var row = new ExchangeRow(ExchangeShop.Item, 77, 12, 41, 2, 352, 25);
        var ticket = new ExchangePurchase(row, 3, 5, now);
        Assert.Equal(ExchangeState.Waiting, ticket.Read(6, now));
        Assert.Equal(ExchangeState.Received, ticket.Read(11, now.AddSeconds(3)));
        Assert.Equal(ExchangeState.TimedOut, ticket.Read(6, now.AddSeconds(12)));
    }
}
