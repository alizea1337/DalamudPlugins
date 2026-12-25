using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class RecipeVendorSpendingTests
{
    [Fact]
    public void The_starting_limit_is_the_ceiling_unless_the_run_started_unlimited()
    {
        var budget = new VendorSpending();
        budget.Reset(1000);
        budget.Order(31, 0, 4, 200, DateTime.UnixEpoch);
        Assert.Equal(200L, budget.Remaining(0));
        Assert.Equal(200L, budget.Remaining(1500));
        Assert.Equal(50L, budget.Remaining(850));
        Assert.Equal(0L, budget.Remaining(600));
        Assert.False(budget.WithinLimit(600));
        Assert.True(budget.WithinLimit(800));
        budget.Reset(0);
        Assert.Null(budget.Remaining(0));
        Assert.Equal(500L, budget.Remaining(500));
        Assert.Equal(1500L, budget.Remaining(1500));
    }

    [Theory]
    [InlineData(150, 999, 99)]
    [InlineData(40, 999, 40)]
    [InlineData(3, 1, 1)] // gear is handed over one at a time
    [InlineData(30, 12, 12)]
    [InlineData(5, 0, 1)] // a stack size that can't be read
    public void One_purchase_never_asks_for_more_than_a_stack(int left, int stackSize, int amount)
        => Assert.Equal(amount, VendorPurchase.AtOnce(left, stackSize));

    [Fact]
    public void A_lingering_question_after_yes_cannot_refund_the_budget_before_a_late_receipt()
    {
        var budget = new VendorSpending();
        var buyer = new object();
        var now = DateTime.UnixEpoch;
        budget.Reset(1000);
        budget.Order(31, 0, 4, 200, now, buyer);
        Assert.True(budget.CanDecline(buyer));
        Assert.False(budget.CanDecline(new object()));
        Assert.True(budget.TryConfirm(now, false, buyer));
        Assert.False(budget.CanDecline(buyer));
        Assert.False(budget.WithinLimit(500));
        Assert.False(budget.TryConfirm(now.AddSeconds(1), false, buyer));
        Assert.Equal(ExchangeState.Waiting, budget.Read(0, now.AddSeconds(2), buyer));
        Assert.Equal(200L, budget.Remaining(1000));
        Assert.Equal(ExchangeState.Received, budget.Read(4, now.AddSeconds(3), buyer));
        Assert.Equal(200L, budget.Remaining(1000));
    }

    [Fact]
    public void Cancelling_after_yes_clears_the_pending_item_but_keeps_its_price()
    {
        var budget = new VendorSpending();
        var buyer = new object();
        var now = DateTime.UnixEpoch;
        budget.Reset(1000);
        budget.Order(31, 0, 4, 200, now, buyer);
        Assert.True(budget.TryConfirm(now, false, buyer));

        budget.Cancel(declined: true, buyer);
        Assert.Equal(0u, budget.PendingItem);
        Assert.Equal(200L, budget.Remaining(1000));
        Assert.False(budget.WithinLimit(500));
    }

    [Fact]
    public void An_unconfirmed_partial_delivery_keeps_the_full_price_reserved()
    {
        var budget = new VendorSpending();
        var now = DateTime.UnixEpoch;
        budget.Reset(1000);
        budget.Order(31, 0, 4, 200, now);
        Assert.Equal(ExchangeState.Waiting, budget.Read(2, now.AddSeconds(11)));
        Assert.Equal(ExchangeState.TimedOut, budget.Read(2, now.AddSeconds(12)));
        Assert.Equal(0u, budget.PendingItem);
        Assert.Equal(200L, budget.Remaining(1000));
    }

    [Fact]
    public void A_partial_receipt_does_not_authorise_another_purchase()
    {
        var budget = new VendorSpending();
        var now = DateTime.UnixEpoch;
        budget.Order(31, owned: 2, amount: 4, price: 200, now);
        Assert.Equal(ExchangeState.Waiting, budget.Read(4, now.AddSeconds(1)));
        Assert.Equal(31u, budget.PendingItem);
        Assert.Equal(200L, budget.Remaining(1000));
        Assert.Equal(ExchangeState.Received, budget.Read(6, now.AddSeconds(2)));
    }

    [Fact]
    public void Two_recipes_share_one_material_and_tackle_allowance_across_travel_and_outside_income()
    {
        var gil = 1_000;
        var budget = new VendorSpending();
        var materialShopper = new object();
        var baitShopper = new object();
        var now = DateTime.UnixEpoch;
        const int cap = 100;

        gil -= 200; // Travel before the first recipe.
        Assert.Equal(100L, Math.Min(gil, budget.Remaining(cap)!.Value));
        budget.Order(31, owned: 0, amount: 1, price: 10, now, materialShopper);
        Assert.Equal(0u, budget.PendingFor(baitShopper));
        budget.Cancel(declined: true, baitShopper);
        Assert.Equal(31u, budget.PendingFor(materialShopper));
        Assert.Equal(ExchangeState.Received, budget.Read(1, now, materialShopper));
        gil -= 10;

        gil += 500; // Income between the recipes.
        Assert.Equal(90L, Math.Min(gil, budget.Remaining(cap)!.Value));
        budget.Order(55, owned: 1, amount: 3, price: 20, now, baitShopper);
        Assert.False(budget.TryConfirm(now, sceneBusy: false, materialShopper));
        Assert.True(budget.TryConfirm(now, sceneBusy: false, baitShopper));
        Assert.Equal(ExchangeState.Received, budget.Read(4, now, baitShopper));
        Assert.Equal(30L, budget.Remaining(cap));
        budget.Reset();
        Assert.Equal(100L, budget.Remaining(cap));
    }
}
