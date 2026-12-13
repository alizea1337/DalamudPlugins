using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class RecipeVendorSpendingTests
{
    [Fact]
    public void The_limit_cannot_be_raised_or_removed_during_a_run_and_can_be_reduced()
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
