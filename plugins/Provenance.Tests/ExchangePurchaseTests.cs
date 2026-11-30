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
