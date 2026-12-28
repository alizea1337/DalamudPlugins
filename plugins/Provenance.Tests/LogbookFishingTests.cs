using System;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public class LogbookFishingTests
{
    [Theory]
    [InlineData(0u, 0u, true, false)]                // Empty first FishParameter row is flagged IsInLog.
    [InlineData(1522u, 52011u, true, true)]          // Triple Threat
    [InlineData(20000u, 20144u, true, true)]         // Wentletrap
    [InlineData(20304u, 0u, false, false)]           // Reserved spear row
    [InlineData(30000u, 17835u, false, false)]       // Timeworn Gaganaskin Map
    [InlineData(30002u, 17948u, true, false)]        // Outside the spearfishing log even if the sheet flag changes
    public void Lists_species_the_game_records(uint row, uint item, bool appearsInLog, bool expected)
        => Assert.Equal(expected, FishingRecords.Listed(row, item, appearsInLog));

    [Fact]
    public void Reads_the_sheet_rows_own_field_including_the_final_rod_species()
    {
        var rod = new byte[191];
        rod[190] = 4;                              // FishParameter row 1522, Triple Threat.
        var spear = new byte[38];
        spear[0] = 1;                             // Wentletrap's SpearfishingItem row 20000.
        Assert.True(FishingRecords.Recorded(1522, rod, 1522, spear, 304));
        Assert.True(FishingRecords.Recorded(20000, rod, 1522, spear, 304));
        Assert.False(FishingRecords.Recorded(20001, rod, 1522, spear, 304));
        Assert.Null(FishingRecords.Recorded(1523, rod, 1522, spear, 304));  // Spare rod byte padding.
        Assert.Null(FishingRecords.Recorded(20304, rod, 1522, spear, 304)); // Outside the physical field.
        Assert.Null(FishingRecords.Recorded(2, [], 1522, spear, 304));      // Records unavailable.
    }

    [Fact]
    public void Leaves_before_a_weather_window_and_skips_a_trip_that_cannot_arrive_in_time()
    {
        var lead = TimeSpan.FromMinutes(3);
        var spot = new SpotCandidate(1, 41, true, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10), false, 700);
        Assert.Equal(TimeSpan.FromMinutes(6), SpotChoice.NextTrip([spot], lead, _ => null)?.In);
        Assert.Equal(TimeSpan.Zero, SpotChoice.NextTrip([spot with { Wait = lead }], lead, _ => null)?.In);
        var late = spot with { Wait = TimeSpan.Zero, Bites = TimeSpan.FromSeconds(15) };
        var next = SpotChoice.NextTrip([late], lead, _ => spot with { Wait = TimeSpan.FromMinutes(2) });
        Assert.Equal(TimeSpan.FromSeconds(15), next?.In); // The worker can set out after the old window ends.
        Assert.Equal(TimeSpan.FromMinutes(2), next?.Spot.Wait); // The next actual bite is later.
        Assert.Null(SpotChoice.NextTrip([spot with { Wait = null }], lead, _ => null));
    }

    [Theory]
    [InlineData(30, 5, 1, 23, 4)]
    [InlineData(30, 5, 1, 1_000, 30)]
    [InlineData(120, 1, 1, 200, 99)]
    [InlineData(10, 0, 1, 100, 0)]
    [InlineData(10, 5, 1, 4, 0)]
    [InlineData(30, 5, 10, 11, 20)] // two exchanges of ten each are paid for
    [InlineData(30, 5, 10, 1_000, 30)]
    public void Buys_at_most_one_affordable_exchange_batch_of_the_requested_bait(int wanted, int price, uint units, int currency, int amount)
        => Assert.Equal(amount, FishingRecords.BaitExchangeAmount(wanted, price, units, currency));

    [Fact]
    public void Can_restock_the_same_bait_again_after_the_first_batch_arrives_and_is_used_up()
    {
        var restock = new BaitRestock();
        Assert.True(restock.Order(25, held: 0));
        Assert.False(restock.Order(25, held: 0));
        Assert.False(restock.Received(held: 0));
        Assert.False(restock.Order(25, held: 0));
        Assert.True(restock.Received(held: 20));
        Assert.False(restock.Order(25, held: 1));
        Assert.True(restock.Order(25, held: 0));
    }

    [Fact]
    public void The_log_requires_the_mooch_chains_tackle_even_with_a_versatile_lure_in_the_bags()
    {
        var fish = ShippedFish.Get(8772); // Shonisaurus, mooched from Mahar.
        const uint versatile = 29717;
        bool Held(uint id) => id == versatile;
        Assert.Equal((fish.Bait, BaitSupply.Exchange), BaitChoice.Find(fish.Bait, 0, Held, _ => false, b => b == fish.Bait));
        Assert.Equal((fish.Bait, BaitSupply.Missing), BaitChoice.Find(fish.Bait, 0, Held, _ => false, _ => false));
        // An ordinary order that permits a substitute retains the existing fallback.
        Assert.Equal((versatile, BaitSupply.Held), BaitChoice.Find(fish.Bait, versatile, Held, _ => false, _ => false));
    }

    [Fact]
    public void Purse_of_Riches_can_wait_for_its_recorded_bite_nearly_a_month_later()
    {
        var now = new DateTimeOffset(2026, 11, 30, 19, 0, 0, TimeSpan.Zero);
        var fish = ShippedFish.Get(49794);
        (uint Weather, int Rate)[] weather = [(1, 40), (2, 40), (3, 5), (4, 10), (7, 5)];
        var window = SpotChoice.Window(fish, ShippedFish.Data, weather, now, FishingRecords.Forecast);
        Assert.Equal(new TimeSpan(28, 4, 46, 40), window.Wait);
    }

    [Fact]
    public void The_log_waits_for_another_run_or_manual_fishing_to_release_the_character()
    {
        Assert.NotNull(FishingRecords.StartBlocker(reelingIn: true, anglerActive: false, gearOut: false));
        Assert.NotNull(FishingRecords.StartBlocker(reelingIn: false, anglerActive: true, gearOut: false));
        Assert.NotNull(FishingRecords.StartBlocker(reelingIn: false, anglerActive: false, gearOut: true));
        Assert.Null(FishingRecords.StartBlocker(reelingIn: false, anglerActive: false, gearOut: false));
    }

    [Fact]
    public void Only_tackle_purchases_use_the_gil_limit_and_an_unanswered_purchase_is_never_sent_twice()
    {
        var spending = new VendorSpending();
        var now = new DateTime(2026, 11, 30, 19, 0, 0, DateTimeKind.Utc);
        spending.Order(41, owned: 2, amount: 5, price: 10, now);
        Assert.Equal(50L, spending.Remaining(100));
        Assert.Null(spending.Remaining(0));
        Assert.Equal(41u, spending.PendingItem);
        Assert.Equal(ExchangeState.Waiting, spending.Read(2, now.AddSeconds(3)));
        Assert.Throws<InvalidOperationException>(() => spending.Order(42, owned: 0, amount: 1, price: 4, now));
        Assert.False(spending.TryConfirm(now, sceneBusy: true));
        Assert.True(spending.TryConfirm(now, sceneBusy: false));
        Assert.False(spending.TryConfirm(now, sceneBusy: false));
        Assert.Equal(ExchangeState.Received, spending.Read(7, now.AddSeconds(4)));
        Assert.Equal(0u, spending.PendingItem);
        Assert.Equal(50L, spending.Remaining(100));

        spending.Order(42, owned: 0, amount: 3, price: 7, now);
        spending.Cancel(declined: true);
        Assert.Equal(50L, spending.Remaining(100));
        spending.Order(42, owned: 0, amount: 3, price: 7, now);
        Assert.Equal(ExchangeState.TimedOut, spending.Read(0, now.AddMinutes(1)));
        Assert.Equal(29L, spending.Remaining(100)); // Still covers a purchase that the game might settle late.
    }

    [Fact]
    public void Leaves_the_stand_when_the_next_real_window_is_beyond_the_preparation_time()
    {
        var lead = TimeSpan.FromMinutes(3);
        Assert.False(FishingRecords.WaitElsewhere(null, lead));
        Assert.False(FishingRecords.WaitElsewhere(TimeSpan.Zero, lead)); // Intuition still up.
        Assert.False(FishingRecords.WaitElsewhere(lead, lead));
        Assert.True(FishingRecords.WaitElsewhere(TimeSpan.FromDays(2), lead));
    }

    [Fact]
    public void A_fishing_hole_left_alone_for_a_while_is_looked_at_again_before_a_later_window_elsewhere()
    {
        TimeSpan[] rests = [TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(4)];
        Assert.Equal(TimeSpan.FromMinutes(4), SpotChoice.RestEndsFirst(null, rests));
        Assert.Equal(TimeSpan.FromMinutes(4), SpotChoice.RestEndsFirst(TimeSpan.FromDays(2), rests));
        // Another hole can be fished before that, or nothing rests.
        Assert.Null(SpotChoice.RestEndsFirst(TimeSpan.Zero, rests));
        Assert.Null(SpotChoice.RestEndsFirst(TimeSpan.FromDays(2), []));
        Assert.Null(SpotChoice.RestEndsFirst(null, []));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_order_sets_out_in_time_for_a_short_window_even_with_zero_lead(bool here)
    {
        var fish = ShippedFish.Get(7906); // Fingers, 87.5 seconds per window.
        var spot = new SpotCandidate(fish.ItemId, fish.Spots[0], true, TimeSpan.FromMinutes(8), TimeSpan.FromSeconds(87.5), here, 0);
        var departure = SpotChoice.NextTrip([spot], SpotChoice.Trip, _ => null)!.Value.In;
        Assert.True(departure > TimeSpan.Zero);
        Assert.True(SpotChoice.Workable(spot with { Wait = spot.Wait - departure }, SpotChoice.Trip));
    }

    [Theory]
    [InlineData(7906u)] // Fingers, 87.5 seconds per window.
    [InlineData(33242u)] // Ealad Skaan, also needs a weather transition.
    public void Can_start_a_short_window_at_the_hole_or_travel_in_time_even_with_zero_lead(uint item)
    {
        var fish = ShippedFish.Get(item);
        var duration = TimeSpan.FromMilliseconds(fish.Window!.Value.On);
        Assert.Equal(TimeSpan.FromSeconds(87.5), duration);
        var open = new SpotCandidate(item, fish.Spots[0], true, TimeSpan.Zero, duration, true, 0);
        var atStand = SpotChoice.ForOneCatch(open, fish, distance: 0);
        Assert.True(SpotChoice.Workable(atStand, TimeSpan.Zero));
        Assert.Equal(TimeSpan.Zero, SpotChoice.NextTrip([atStand], TimeSpan.Zero, _ => null)?.In);
        var away = SpotChoice.ForOneCatch(open with { Here = false, Wait = TimeSpan.FromMinutes(8) }, fish, distance: null);
        var departure = SpotChoice.NextTrip([away], TimeSpan.Zero, _ => null)!.Value.In;
        Assert.True(departure < away.Wait);
        Assert.True(SpotChoice.Workable(away with { Wait = away.Wait - departure }, TimeSpan.Zero));
    }
}
