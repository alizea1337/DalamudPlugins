using System.Collections.Generic;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public class LogSaleReceiptTests
{
    [Fact]
    public void AnExceptionAfterSendingTheShopReplyCannotSendTheSameButtonTwice()
    {
        var prompt = new LogSalePrompt(4, "Sell this stack?", false);
        HashSet<string?> attempted = [];
        var clicks = 0;
        bool Uncertain() { clicks++; throw new System.InvalidOperationException(); }
        Assert.Throws<System.InvalidOperationException>(() => prompt.TrySend(attempted, Uncertain));
        Assert.False(prompt.TrySend(attempted, Uncertain));
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void APreClickRefusalAllowsTheSameVerifiedButtonWhenItBecomesReady()
    {
        var prompt = new LogSalePrompt(4, null, false);
        HashSet<string?> attempted = [];
        Assert.False(prompt.TrySend(attempted, () => false));
        Assert.True(prompt.TrySend(attempted, () => true));
        Assert.False((prompt with { Window = 8 }).TrySend(attempted, () => true));
    }

    [Theory]
    [InlineData(true, false, false, null, true)]
    [InlineData(false, true, false, null, true)]
    [InlineData(false, false, true, null, true)]
    [InlineData(false, false, false, "This item has materia attached. Sell?", true)]
    [InlineData(false, false, false, "Sell the copper ingot for 4 gil?", false)]
    public void TheMerchantCanVetoAnApparentlyEligibleStack(bool collectable, bool materia, bool bonded, string? prompt, bool keep)
    {
        var warning = QuestionShape.Of("This item has materia attached. Sell?");
        Assert.Equal(keep, LogSaleReceipt.MustKeep(collectable, materia, bonded, prompt, [warning]));
    }

    [Theory]
    [InlineData(7, 116, true, true)]
    [InlineData(7, 100, true, false)]   // Moving the stack to storage brings in no gil.
    [InlineData(12, 116, true, false)]  // Rearranging the bags leaves the total unchanged.
    [InlineData(8, 116, true, false)]   // Only part of the selected stack went away.
    [InlineData(7, 116, false, false)]  // The chosen physical stack is still there.
    public void ConfirmsOneWholeStackAfterTheShopPays(int count, int gil, bool slotCleared, bool sold)
    {
        var sale = new LogSaleReceipt(12, 5, 100);
        Assert.Equal(sold, sale.Confirmed(count, gil, slotCleared));
    }

    [Theory]
    [InlineData(299_999, true, true)]
    [InlineData(300_000, true, false)]
    [InlineData(300_000, false, true)]
    [InlineData(999_999_998, false, true)]
    [InlineData(999_999_999, false, false)]
    [InlineData(null, false, false)]
    public void StartsASaleOnlyWhenTheCurrentAccountCanReceiveGil(int? gil, bool trial, bool eligible)
        => Assert.Equal(eligible, LogSaleReceipt.CanReceiveGil(gil, trial));

    [Theory]
    [InlineData(299_999, 1, 2, false, false)]
    [InlineData(299_994, 2, 3, false, true)]
    [InlineData(299_994, 2, 3, true, false)]    // HQ cobalt ingots sell for three gil each.
    [InlineData(299_972, 12, 2, true, true)]    // HQ cobalt alloy ingots sell for fourteen gil each.
    [InlineData(299_973, 12, 2, true, false)]
    [InlineData(299_978, 10, 2, true, true)]    // HQ chigusa ingots sell for eleven gil each.
    [InlineData(0, 0, 99, false, false)]
    public void RequiresRoomForTheWholeStackBeforeClickingSell(int gil, uint price, int quantity, bool hq, bool canSell)
        => Assert.Equal(canSell, LogSaleReceipt.CanReceiveGil(gil, true, price, quantity, hq));

    [Theory]
    [InlineData(true, 12, true, true)]
    [InlineData(false, 12, true, false)]   // The merchant still has a transaction in progress.
    [InlineData(true, 7, true, false)]     // The selected quantity is no longer accounted for.
    [InlineData(true, 12, false, false)]   // A matching stack has moved into another slot.
    public void ResumesAfterDecliningOnlyWhenTheMerchantAndInventoryAgree(bool idle, int count, bool sameSlot, bool safe)
        => Assert.Equal(safe, new LogSaleReceipt(12, 5, 100).Declined(true, idle, count, sameSlot));

    [Fact]
    public void AnUnchangedStackAloneCannotClearAnUncertainSaleOnResume()
        => Assert.False(new LogSaleReceipt(12, 5, 100).Declined(false, true, 12, true));
}
