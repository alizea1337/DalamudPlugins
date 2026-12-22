using System.Collections.Generic;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>What the shopper does when a vendor stop fails: buy elsewhere, and which items the failure belongs to.</summary>
public sealed class VendorSwitchTests
{
    private const uint Mistletoe = 1, Sand = 2, Mica = 3;
    private sealed record Offer(string Npc);

    private static readonly Dictionary<uint, Offer> Others = new() { [Mistletoe] = new Offer("Another sundries vendor"), [Mica] = new Offer("Mogmul") };
    private static Offer? Other(uint item) => Others.GetValueOrDefault(item);

    [Fact]
    public void Only_the_items_no_other_vendor_sells_carry_the_failure()
    {
        var plan = VendorSwitch.Plan([Mistletoe, Sand], Other, VendorStopFailure.Refused);

        Assert.Equal(new uint[] { Sand }, plan.Stranded);
        Assert.False(plan.Switch);
    }

    [Fact]
    public void When_every_item_is_sold_elsewhere_the_shopper_switches_and_nothing_is_blamed()
    {
        var plan = VendorSwitch.Plan([Mistletoe, Mica], Other, VendorStopFailure.OutOfReach);

        Assert.True(plan.Switch);
        Assert.Empty(plan.Stranded);
        Assert.Equal(new[] { (Mistletoe, Others[Mistletoe]), (Mica, Others[Mica]) }, plan.Moved);
        Assert.True(plan.TurnAway);
    }

    [Fact]
    public void A_failure_any_trip_would_have_neither_switches_nor_blames_an_item_nor_turns_the_vendor_away()
    {
        // Stopped by the player, a teleport that failed, a timeout, a transport window left open: not the vendor's.
        var plan = VendorSwitch.Plan([Mistletoe, Sand], Other, VendorStopFailure.Other);

        Assert.False(plan.Switch);
        Assert.Empty(plan.Stranded);
        Assert.Empty(plan.Moved);
        Assert.False(plan.TurnAway);
    }

    [Fact]
    public void An_exchange_that_turned_the_buyer_away_hands_all_its_orders_to_others_or_none()
    {
        var all = VendorSwitch.Exchange([Mistletoe, Mica], Other, VendorStopFailure.Refused, turnedAway: 1, windowOpened: false);
        Assert.True(all.Switch);
        Assert.Equal(new[] { (Mistletoe, Others[Mistletoe]), (Mica, Others[Mica]) }, all.Moved);

        // Sand is sold at this exchange only: the mistletoe stays with it, so the scrips aren't spent on half a list.
        Assert.False(VendorSwitch.Exchange([Mistletoe, Sand], Other, VendorStopFailure.Refused, turnedAway: 1, windowOpened: false).Switch);
        Assert.False(VendorSwitch.Exchange([Mistletoe], Other, VendorStopFailure.Other, turnedAway: 0, windowOpened: false).Switch);
    }

    [Fact]
    public void Once_its_window_was_open_an_exchange_is_not_left_for_another()
        => Assert.False(VendorSwitch.Exchange([Mistletoe], Other, VendorStopFailure.Refused, turnedAway: 1, windowOpened: true).Switch);

    [Fact]
    public void Three_exchanges_are_tried_and_no_fourth()
    {
        Assert.True(VendorSwitch.Exchange([Mistletoe], Other, VendorStopFailure.OutOfReach, turnedAway: 2, windowOpened: false).Switch);
        Assert.False(VendorSwitch.Exchange([Mistletoe], Other, VendorStopFailure.OutOfReach, turnedAway: 3, windowOpened: false).Switch);
    }

    [Fact]
    public void A_later_list_starts_elsewhere_for_what_it_would_buy_at_an_exchange_that_turned_the_run_away()
    {
        const uint refused = 10, fine = 11;

        var moved = VendorSwitch.Avoid([(Mistletoe, refused), (Mica, fine)], new HashSet<uint> { refused }, Other);

        Assert.Equal(Others[Mistletoe], Assert.Single(moved, m => m.Key == Mistletoe).Value);
        Assert.Single(moved);
    }

    [Fact]
    public void A_later_list_stays_with_the_exchange_when_part_of_it_is_sold_nowhere_else()
    {
        const uint refused = 10, alsoRefused = 11;

        var moved = VendorSwitch.Avoid([(Mistletoe, refused), (Sand, refused), (Mica, alsoRefused)],
            new HashSet<uint> { refused, alsoRefused }, Other);

        Assert.Equal(new[] { Mica }, moved.Keys);
    }

    [Fact]
    public void Another_exchange_counts_only_with_the_same_price()
    {
        const uint purpleScrips = 33913, orangeScrips = 41784;
        var price = new ExchangePrice(purpleScrips, Cost: 25, Units: 1);
        bool Switches(ExchangePrice elsewhere)
            => VendorSwitch.Exchange([Mistletoe], _ => elsewhere == price ? new Offer("Another exchange") : null,
                VendorStopFailure.Refused, turnedAway: 1, windowOpened: false).Switch;

        Assert.True(Switches(new ExchangePrice(purpleScrips, Cost: 25, Units: 1)));
        Assert.False(Switches(new ExchangePrice(orangeScrips, Cost: 25, Units: 1)));
        Assert.False(Switches(new ExchangePrice(purpleScrips, Cost: 50, Units: 1)));
        // Cheaper changes the plan's scrip budget just as well.
        Assert.False(Switches(new ExchangePrice(purpleScrips, Cost: 20, Units: 1)));
        Assert.False(Switches(new ExchangePrice(purpleScrips, Cost: 25, Units: 3)));
    }
}
