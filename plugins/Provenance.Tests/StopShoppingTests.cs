using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>What a stop does with a shopper, from the way to the vendor to the shop's receipt.</summary>
public sealed class StopShoppingTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private readonly VendorSpending spending = new();
    private readonly object shopper = new();

    private StopShopping OnStop(bool atVendor) => StopShoppingRule.For(atVendor, spending, shopper);

    [Fact]
    public void On_the_way_a_stop_ends_the_trip_at_once()
        => Assert.Equal(StopShopping.EndNow, OnStop(atVendor: false));

    [Fact]
    public void At_the_vendor_with_nothing_ordered_its_windows_are_left_first()
    {
        Assert.Equal(StopShopping.LeaveWindows, OnStop(atVendor: true));
        // A shopper without a ledger has windows to leave too.
        Assert.Equal(StopShopping.LeaveWindows, StopShoppingRule.For(atVendor: true, null, shopper));
    }

    [Fact]
    public void An_order_without_its_Yes_is_declined_and_costs_nothing()
    {
        spending.Reset(1000);
        spending.Order(31, 0, 4, 200, Now, shopper);
        Assert.Equal(StopShopping.DeclineOrder, OnStop(atVendor: true));

        spending.Cancel(declined: true, shopper);
        Assert.Equal(StopShopping.LeaveWindows, OnStop(atVendor: true));
        Assert.Equal(1000L, spending.Remaining(1000));
    }

    [Fact]
    public void After_the_Yes_the_receipt_is_waited_for_and_the_purchase_stays_counted()
    {
        spending.Reset(1000);
        spending.Order(31, 0, 4, 200, Now, shopper);
        Assert.True(spending.TryConfirm(Now, sceneBusy: false, shopper));
        Assert.Equal(StopShopping.AwaitReceipt, OnStop(atVendor: true));

        Assert.Equal(ExchangeState.Received, spending.Read(4, Now.AddSeconds(1), shopper));
        Assert.Equal(StopShopping.LeaveWindows, OnStop(atVendor: true));
        Assert.Equal(200L, spending.Remaining(1000));
    }

    [Fact]
    public void A_second_stop_ends_at_once_unless_an_order_is_open()
    {
        Assert.True(StopShoppingRule.EndsOnSecondStop(OnStop(atVendor: false)));
        Assert.True(StopShoppingRule.EndsOnSecondStop(OnStop(atVendor: true)));

        spending.Reset(1000);
        spending.Order(31, 0, 4, 200, Now, shopper);
        // Its question isn't up yet, or the can't-equip warning got its Yes: neither is in the ledger, and it can't be declined yet.
        Assert.False(StopShoppingRule.EndsOnSecondStop(OnStop(atVendor: true)));

        Assert.True(spending.TryConfirm(Now, sceneBusy: false, shopper));
        Assert.False(StopShoppingRule.EndsOnSecondStop(OnStop(atVendor: true)));

        Assert.Equal(ExchangeState.Received, spending.Read(4, Now.AddSeconds(1), shopper));
        Assert.True(StopShoppingRule.EndsOnSecondStop(OnStop(atVendor: true)));
    }

    [Fact]
    public void A_pause_on_the_way_waits_for_the_vendors_list_unless_the_character_sits()
    {
        Assert.False(StopShoppingRule.PauseHoldsNow(beforeNextPurchase: false, cantGoOn: false, OnStop(atVendor: false)));
        // Seated, the character never gets to that vendor: the trip would fail and end the run.
        Assert.True(StopShoppingRule.PauseHoldsNow(beforeNextPurchase: false, cantGoOn: true, OnStop(atVendor: false)));
    }

    [Fact]
    public void At_the_vendor_a_pause_before_the_next_purchase_or_of_a_seated_character_holds_with_nothing_ordered()
    {
        Assert.False(StopShoppingRule.PauseHoldsNow(beforeNextPurchase: false, cantGoOn: false, OnStop(atVendor: true)));
        Assert.True(StopShoppingRule.PauseHoldsNow(beforeNextPurchase: true, cantGoOn: false, OnStop(atVendor: true)));
        Assert.True(StopShoppingRule.PauseHoldsNow(beforeNextPurchase: false, cantGoOn: true, OnStop(atVendor: true)));

        // An order is settled first, with its Yes or without.
        spending.Order(31, 0, 4, 200, Now, shopper);
        Assert.False(StopShoppingRule.PauseHoldsNow(beforeNextPurchase: true, cantGoOn: true, OnStop(atVendor: true)));
        Assert.True(spending.TryConfirm(Now, sceneBusy: false, shopper));
        Assert.False(StopShoppingRule.PauseHoldsNow(beforeNextPurchase: true, cantGoOn: true, OnStop(atVendor: true)));
    }

    [Fact]
    public void An_order_of_another_shopper_on_the_same_ledger_is_not_this_ones_to_decline()
    {
        spending.Order(31, 0, 4, 200, Now, new object());
        Assert.Equal(StopShopping.LeaveWindows, OnStop(atVendor: true));
        Assert.Equal(StopShopping.EndNow, OnStop(atVendor: false));
    }

    [Fact]
    public void A_stop_waits_longer_than_a_receipt_may_take()
        => Assert.True(StopShoppingRule.Within > TimeSpan.FromSeconds(ExchangeReceipt.TimeoutSeconds));

    private LastLook Look(int missingNow, int ordered, double seconds = 1, bool readable = true)
        => StopShoppingRule.BeforeYes(spending.CanDecline(shopper), readable,
            StartRules.RecheckPurchase(Missing(missingNow), ordered) != null, TimeSpan.FromSeconds(seconds));

    /// <summary>The vendor line of a plan that is still short of this many.</summary>
    private static PlanLine? Missing(int dyes) => Planner.Build(
        new Order { Lines = [new OrderLine(FakeCatalog.FancyDye, 5, mode: OrderMode.RestockTo)] }, new FakeCatalog(),
        new Dictionary<uint, int> { [FakeCatalog.FancyDye] = 5 - dyes }, new PlannerOptions { PreferVendor = true, VendorMaxPrice = 0 })[FakeCatalog.FancyDye];

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void Stock_found_after_the_amount_was_chosen_declines_the_order_and_frees_its_gil(int missingNow)
    {
        spending.Reset(1000);
        spending.Order(FakeCatalog.FancyDye, 3, 2, 200, Now, shopper);
        Assert.Equal(LastLook.Decline, Look(missingNow, ordered: 2));
        spending.Cancel(declined: true, shopper);
        Assert.Equal(1000L, spending.Remaining(1000));
    }

    [Fact]
    public void An_order_that_is_still_needed_gets_its_one_Yes()
    {
        spending.Order(FakeCatalog.FancyDye, 3, 2, 200, Now, shopper);
        Assert.Equal(LastLook.GoOn, Look(missingNow: 2, ordered: 2));
        Assert.Equal(LastLook.GoOn, Look(missingNow: 5, ordered: 2));
    }

    [Fact]
    public void An_order_whose_Yes_is_sent_is_neither_declined_nor_confirmed_again()
    {
        spending.Order(FakeCatalog.FancyDye, 3, 2, 200, Now, shopper);
        Assert.True(spending.TryConfirm(Now, sceneBusy: false, shopper));
        Assert.Equal(LastLook.GoOn, Look(missingNow: 0, ordered: 2));
        Assert.Equal(LastLook.GoOn, Look(missingNow: 0, ordered: 2, readable: false));
        Assert.False(spending.TryConfirm(Now.AddSeconds(1), sceneBusy: false, shopper));
    }

    [Fact]
    public void Unreadable_bags_hold_the_Yes_and_decline_it_well_before_the_receipts_time_limit()
    {
        spending.Order(FakeCatalog.FancyDye, 3, 2, 200, Now, shopper);
        Assert.Equal(LastLook.Hold, Look(missingNow: 2, ordered: 2, seconds: 1, readable: false));
        Assert.Equal(LastLook.Hold, Look(missingNow: 2, ordered: 2, seconds: 5.9, readable: false));
        Assert.Equal(LastLook.GoOn, Look(missingNow: 2, ordered: 2, seconds: 5.9));
        Assert.Equal(LastLook.Decline, Look(missingNow: 2, ordered: 2, seconds: 6, readable: false));
        Assert.False(spending.ReceiptExpired(Now.AddSeconds(6), shopper));
    }
}
