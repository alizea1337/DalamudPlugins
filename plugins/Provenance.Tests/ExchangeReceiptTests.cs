using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class ExchangeReceiptTests
{
    private static readonly DateTime Start = new(2026, 1, 1);

    [Fact]
    public void A_purchase_confirms_an_enabled_button_once_and_waits_for_the_item()
    {
        var receipt = new ExchangeReceipt(owned: 2, buying: true, Start);
        Assert.False(receipt.TryConfirm(Start, sceneBusy: true, buttonReady: true));
        Assert.False(receipt.TryConfirm(Start, sceneBusy: false, buttonReady: false));
        Assert.True(receipt.TryConfirm(Start, sceneBusy: false, buttonReady: true));
        Assert.False(receipt.TryConfirm(Start, sceneBusy: false, buttonReady: true));
        Assert.Equal(ExchangeState.Waiting, receipt.Read(2, Start.AddSeconds(3)));
        Assert.Equal(ExchangeState.Received, receipt.Read(3, Start.AddSeconds(5)));
    }

    [Fact]
    public void Appraisal_waits_for_readable_bags_and_scrips_even_when_the_updates_arrive_apart()
    {
        var receipt = new ExchangeReceipt(owned: 2, buying: false, Start, balanceBefore: 60);
        Assert.Equal(ExchangeState.Waiting, receipt.Read(null, Start.AddSeconds(1), balance: 76));
        Assert.Equal(ExchangeState.Waiting, receipt.Read(2, Start.AddSeconds(2), balance: 76));
        Assert.Equal(ExchangeState.Waiting, receipt.Read(1, Start.AddSeconds(3), balance: 60));
        Assert.Equal(ExchangeState.Waiting, receipt.Read(1, Start.AddSeconds(4)));
        Assert.Equal(ExchangeState.Received, receipt.Read(1, Start.AddSeconds(5), balance: 76));
        var timeout = Start.AddSeconds(ExchangeReceipt.TimeoutSeconds);
        Assert.Equal(ExchangeState.TimedOut, receipt.Read(null, timeout, balance: 76));
        Assert.Equal(ExchangeState.TimedOut, receipt.Read(1, timeout, balance: 60));
    }

    [Fact]
    public void An_unchanged_trade_times_out_and_only_an_inventory_decrease_confirms_a_turn_in()
    {
        var receipt = new ExchangeReceipt(owned: 4, buying: false, Start);
        Assert.Equal(ExchangeState.Waiting, receipt.Read(5, Start.AddSeconds(1)));
        Assert.Equal(ExchangeState.Received, receipt.Read(3, Start.AddSeconds(2)));
        Assert.Equal(ExchangeState.TimedOut, receipt.Read(4, Start.AddSeconds(15)));
        Assert.False(receipt.TryConfirm(Start.AddSeconds(15), sceneBusy: false, buttonReady: true));
    }
}
