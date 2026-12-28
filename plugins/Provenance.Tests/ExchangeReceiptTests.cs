using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class ExchangeReceiptTests
{
    /// <summary>A visit's own time limit leaves what was sent just before it the receipt's whole time.</summary>
    [Fact]
    public void AVisitLastsUntilWhatWasJustSentIsAnswered()
    {
        var now = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        var visitEnds = now.AddSeconds(60);
        Assert.Equal(visitEnds, ExchangeReceipt.VisitUntil(visitEnds, sent: now.AddSeconds(5)));
        Assert.True(ExchangeReceipt.VisitUntil(visitEnds, sent: now.AddSeconds(58)) > now.AddSeconds(58 + ExchangeReceipt.TimeoutSeconds));
    }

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
    public void Appraisal_requires_a_readable_starting_balance_even_when_the_earlier_balance_was_zero()
    {
        Assert.Null(ExchangeReceipt.ForAppraisal(owned: 2, balance: null, Start));
        Assert.Null(ExchangeReceipt.ForAppraisal(owned: 0, balance: 60, Start));
        var empty = ExchangeReceipt.ForAppraisal(owned: 2, balance: 0, Start);
        Assert.NotNull(empty);
        Assert.Equal(ExchangeState.Waiting, empty.Read(1, Start.AddSeconds(1)));
        Assert.Equal(ExchangeState.Received, empty.Read(1, Start.AddSeconds(2), balance: 16));
        var loaded = ExchangeReceipt.ForAppraisal(owned: 2, balance: 60, Start);
        Assert.NotNull(loaded);
        Assert.Equal(ExchangeState.Waiting, loaded.Read(1, Start.AddSeconds(1), balance: null));
        Assert.Equal(ExchangeState.TimedOut, loaded.Read(1, Start.AddSeconds(12), balance: 60));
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
