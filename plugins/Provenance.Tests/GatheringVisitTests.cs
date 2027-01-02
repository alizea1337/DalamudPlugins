using System;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Gathering;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public class GatheringVisitTests
{
    private static readonly GatherSlot Orange = new(0, 7595, 1, 0, false, false, false, false, false);
    private static readonly GatherSlot Bamboo = Orange with { Index = 1, ItemId = 5365 };
    private static readonly GatherPoint Point = new(31026, 232, 139, 17, 50, true, 0x380, 0, 50, false, true);
    private static readonly GatheringSite Site = new(232, 139, default, 12, true, 0x380, 17);
    private static readonly GatheringDiscovery Discovery = new(283, 5365, 50, "Bamboo Stick", 5365, 0, 120, false);
    private static readonly LogEntry Entry = new(283, 5365, 17, 50, "Bamboo Stick");

    [Fact]
    public void Only_the_planned_direct_point_can_request_a_shared_visit()
    {
        var here = Site with { Point = 31026 };
        Assert.Equal(new DiscoveryStop(31026, true, true), here.Stop(Discovery, 139, 17));
        Assert.Equal(new DiscoveryStop(31026, false, false), here.Stop(Discovery, 134, 16));
        Assert.Equal(0u, here.Stop(Discovery with { Collectable = true }, 139, 17).Point);
        Assert.Equal(0u, here.Stop(Discovery with { NodeItemId = 12 }, 139, 17).Point);
        Assert.Equal(0u, here.Stop(Discovery with { QuestId = 5 }, 139, 17).Point);
    }

    [Fact]
    public void A_timed_item_can_load_late_but_an_unusable_window_does_not_repeat_forever()
    {
        var stall = new NodeStall();
        var now = DateTime.UnixEpoch;
        Assert.Equal(SlotAvailability.Wait, stall.TimedSlot(Orange.ItemId, [], now));
        Assert.Equal(SlotAvailability.Wait, stall.TimedSlot(Orange.ItemId, [Bamboo], now.AddSeconds(2)));
        Assert.Equal(SlotAvailability.Ready, stall.TimedSlot(Orange.ItemId, [Bamboo, Orange], now.AddSeconds(2.5)));
        Assert.Equal(SlotAvailability.Wait, stall.TimedSlot(Orange.ItemId, [Bamboo], now.AddSeconds(3)));
        Assert.Equal(SlotAvailability.Wait, stall.TimedSlot(Orange.ItemId, [Orange, Orange], now.AddSeconds(5.9)));
        Assert.Equal(SlotAvailability.Missing, stall.TimedSlot(Orange.ItemId, [Bamboo], now.AddSeconds(6)));
        stall.Reset();
        Assert.Equal(SlotAvailability.Wait, stall.TimedSlot(Orange.ItemId, [Bamboo], now.AddSeconds(8)));
    }

    [Fact]
    public void A_zero_yield_ordinary_slot_is_not_usable_but_special_items_keep_their_own_rules()
    {
        var stall = new NodeStall();
        var now = DateTime.UnixEpoch;
        var pending = Orange with { Yield = 0 };
        Assert.Equal(SlotAvailability.Wait, stall.TimedSlot(Orange.ItemId, [pending], now));
        Assert.Equal(SlotAvailability.Missing, stall.TimedSlot(Orange.ItemId, [pending], now.AddSeconds(3)));
        Assert.Equal(SlotAvailability.Ready, stall.TimedSlot(Orange.ItemId, [Orange], now.AddSeconds(4)));
        foreach (var special in new[] { pending with { Collectable = true }, pending with { Hidden = true }, pending with { Rare = true } })
            Assert.Equal(SlotAvailability.Ready, stall.TimedSlot(Orange.ItemId, [special], now));
    }

    [Fact]
    public void Selecting_another_discovery_ends_output_ownership_before_the_next_click()
    {
        var now = DateTime.UnixEpoch;
        var clicked = new GatheringClick(Orange.ItemId, now.AddSeconds(3));
        Assert.Equal(Orange.ItemId, clicked.OwnedItem(now, true, null));
        Assert.Equal(0u, clicked.OwnedItem(now, false, null));
        Assert.Equal(0u, clicked.OwnedItem(now.AddSeconds(4), true, null));
        Assert.Equal(0u, clicked.OwnedItem(now.AddSeconds(1), true, Bamboo.ItemId));
        var second = new GatheringClick(Bamboo.ItemId, now.AddSeconds(4));
        Assert.Equal(Bamboo.ItemId, second.OwnedItem(now.AddSeconds(2), true, Bamboo.ItemId));
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 2)]
    [InlineData(false, 4)]
    [InlineData(false, null)]
    public void A_missed_discovery_cannot_claim_a_manual_success_on_the_same_slot(bool actionSeen, int? remaining)
    {
        var start = DateTimeOffset.UnixEpoch;
        var click = new GatheringClick(Bamboo.ItemId, start.UtcDateTime.AddSeconds(3), 3);
        var active = click.Observe(actionSeen, 3, start.UtcDateTime);
        Assert.Equal(Bamboo.ItemId, active.OwnedItem(start.UtcDateTime, true, Bamboo.ItemId));
        var missed = active.Observe(false, remaining, start.UtcDateTime);
        var now = start.AddSeconds(1);
        Assert.Equal(0u, missed.OwnedItem(now.UtcDateTime, true, Bamboo.ItemId));
        Assert.Equal(0u, missed.Observe(true, 3, now.UtcDateTime).OwnedItem(now.UtcDateTime, true, null));

        var bags = new LogBagItem[LogOutputLedger.Slots];
        var ledger = new LogOutputLedger();
        ledger.Observe(bags, start);
        LogOutputAction? tag = missed.OwnedItem(now.UtcDateTime, true, Bamboo.ItemId) != 0 ? LogOutputAction.Gather : null;
        bags[0] = new(Bamboo.ItemId, false, 1);
        ledger.Observe(bags, now, _ => tag);
        ledger.BagIncrease(0, Bamboo.ItemId, false, 1, now, tag);
        ledger.Produced(Bamboo.ItemId, false, 1, now, action: LogOutputAction.Gather, ownsAction: tag != null);
        ledger.Observe(bags, now.AddSeconds(3));
        Assert.Equal(0, ledger.InBags(Bamboo.ItemId, false));
        Assert.Null(ledger.Next(_ => 0));
    }

    /// <summary>
    /// Plays one swing of the run, and what follows, an event every 100 ms, as a run sees it: the bags are read first in each frame, then the
    /// gathering window. "swing" and "end" are the gathering action, "left" one attempt less, "credit" the log's entry (the run turns to
    /// the next item), "wait" half a second. Returns the run's units and whether its stack could be sold.
    /// </summary>
    private static (int Units, bool Saleable) Play(string events, int owned = 0)
    {
        const int attempts = 4;
        var now = DateTimeOffset.UnixEpoch;
        var click = new GatheringClick(Orange.ItemId, now.UtcDateTime.AddSeconds(3), attempts);
        var bags = new LogBagItem[LogOutputLedger.Slots];
        if (owned > 0) bags[0] = new(Orange.ItemId, false, owned);
        var ledger = new LogOutputLedger();
        ledger.Observe(bags, now);
        var (executing, left, gained) = (false, attempts, false);
        uint? followUp = null;
        LogOutputAction? Claim() => !gained && click.OwnedItem(now.UtcDateTime, true, followUp) == Orange.ItemId ? LogOutputAction.Gather : null;
        foreach (var what in events.Split(' '))
        {
            now = now.AddMilliseconds(100);
            if (what == "swing") executing = true;
            if (what == "end") executing = false;
            if (what == "left") left--;
            if (what == "credit") followUp = Bamboo.ItemId;
            if (what == "wait") now = now.AddMilliseconds(400);
            if (what == "message") ledger.Produced(Orange.ItemId, false, 1, now, action: LogOutputAction.Gather, ownsAction: Claim() != null);
            if (what == "gain") bags[0] = new(Orange.ItemId, false, bags[0].Quantity + 1);
            ledger.Observe(bags, now, _ => Claim());
            if (what == "gain")
            {
                ledger.BagIncrease(0, Orange.ItemId, false, 1, now, Claim());
                gained |= Claim() != null;
            }
            click = click.Observe(executing, left, now.UtcDateTime);
        }
        ledger.Observe(bags, now.AddSeconds(5));
        return (ledger.InBags(Orange.ItemId, false), ledger.Next(_ => 0) != null);
    }

    [Theory]
    [InlineData("swing gain message left end")]
    [InlineData("swing left gain message end")]
    [InlineData("swing left message gain end")]
    [InlineData("swing left end gain message")]
    [InlineData("swing end left gain message")]
    [InlineData("swing end message left gain")]
    [InlineData("swing end left wait gain message")]
    public void The_yield_of_the_runs_own_swing_is_the_runs_in_whatever_order_the_game_shows_it(string events)
    {
        Assert.Equal((1, true), Play(events));
        Assert.Equal((1, false), Play(events, owned: 5)); // a stack shared with the player's own stays
    }

    [Theory]
    // By hand after a miss, as soon as the game allows it or later.
    [InlineData("swing left end swing gain message left", 0)]
    [InlineData("swing end left swing message gain left", 0)]
    [InlineData("swing left end swing wait gain message", 0)]
    [InlineData("swing left left gain message", 0)]
    [InlineData("swing left wait wait gain message", 0)]
    [InlineData("swing end wait wait left gain message", 0)]
    // By hand after the run's own yield. At most that one is the run's, and the stack isn't sold.
    [InlineData("swing left gain message end swing gain message", 1)]
    [InlineData("swing left gain message end wait wait wait wait wait swing gain message", 1)]
    // The log's credit came first. The run has turned to the next item, and this yield is left to the player.
    [InlineData("swing left credit gain message", 0)]
    public void Nothing_gathered_by_hand_can_be_sold(string events, int most)
    {
        foreach (var owned in new[] { 0, 5 })
        {
            var (units, saleable) = Play(events, owned);
            Assert.InRange(units, 0, most);
            Assert.False(saleable);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_second_manual_gather_during_handoff_cannot_become_saleable(bool sameStack)
    {
        var start = DateTimeOffset.UnixEpoch;
        var click = new GatheringClick(Orange.ItemId, start.UtcDateTime.AddSeconds(3));
        var bags = new LogBagItem[LogOutputLedger.Slots];
        var ledger = new LogOutputLedger();
        ledger.Observe(bags, start);
        void Result(int slot, DateTimeOffset now, uint? followUp)
        {
            LogOutputAction? action = click.OwnedItem(now.UtcDateTime, true, followUp) == Orange.ItemId ? LogOutputAction.Gather : null;
            bags[slot] = new(Orange.ItemId, false, bags[slot].Quantity + 1);
            ledger.Observe(bags, now, _ => action);
            ledger.BagIncrease(slot, Orange.ItemId, false, 1, now, action);
            ledger.Produced(Orange.ItemId, false, 1, now, action: LogOutputAction.Gather, ownsAction: action != null);
        }
        Result(0, start, null);
        Result(sameStack ? 0 : 1, start.AddMilliseconds(700), Bamboo.ItemId);
        ledger.Observe(bags, start.AddSeconds(4));
        Assert.True(ledger.InBags(Orange.ItemId, false) <= 1);
        if (sameStack) Assert.Null(ledger.Next(_ => 0));
    }

    [Fact]
    public void Next_swing_uses_the_new_slot_index_only_after_integrity_changes()
    {
        var offer = GatheringOffer.After(31026, 4, Orange, [Orange, Bamboo])!;
        Assert.Equal(31026u, offer.Point);
        Assert.Equal([Bamboo.ItemId], offer.Items);
        var moved = Bamboo with { Index = 5 };
        Assert.Equal(moved, offer.Next(Bamboo.ItemId, Orange.ItemId, true, 3, [Orange, moved]).Slot);
        Assert.Null(offer.Next(Bamboo.ItemId, Orange.ItemId, true, 4, [Bamboo]).Slot);
        Assert.Null(offer.Next(Bamboo.ItemId, Orange.ItemId, true, 0, [Bamboo]).Slot);
        Assert.Null(offer.Next(Bamboo.ItemId, Orange.ItemId, true, 3, [Orange]).Slot);
        Assert.Null(offer.Next(Bamboo.ItemId, Orange.ItemId, true, 3, [moved, Bamboo]).Slot);
        Assert.Null(offer.Next(Orange.ItemId, Orange.ItemId, true, 3, [Orange]).Slot);
        Assert.Null(GatheringOffer.After(31026, 1, Orange, [Orange, Bamboo]));
        Assert.Null(GatheringOffer.After(0, 2, Orange, [Orange, Bamboo]));
    }

    [Fact]
    public void No_follow_up_after_the_click_receipt_expires_or_while_a_swing_is_unconfirmed()
    {
        var offer = GatheringOffer.After(31026, 4, Orange, [Orange, Bamboo])!;
        Assert.False(offer.Next(Bamboo.ItemId, Orange.ItemId, true, 3, [Bamboo]).Wait);
        Assert.True(offer.Next(Bamboo.ItemId, Orange.ItemId, true, 4, [Bamboo]).Wait);
        Assert.True(offer.Next(Bamboo.ItemId, Bamboo.ItemId, true, 3, [Bamboo]).Wait);
        Assert.Null(offer.Next(Bamboo.ItemId, Orange.ItemId, false, 3, [Bamboo]).Slot);
        Assert.Null(offer.Next(Bamboo.ItemId, Orange.ItemId, true, 2, [Bamboo]).Slot);
        Assert.Null(GatheringOffer.After(31026, 3, Orange, [Orange, Bamboo, Bamboo]));
    }

    [Fact]
    public void A_changed_or_special_slot_is_never_an_extra_discovery()
    {
        var offer = GatheringOffer.After(31026, 3, Orange, [Orange, Bamboo])!;
        foreach (var other in new[] { Bamboo with { Hidden = true }, Bamboo with { Collectable = true },
                     Bamboo with { Rare = true }, Bamboo with { Yield = 0 }, Bamboo with { ItemId = 0 } })
        {
            Assert.Null(GatheringOffer.After(31026, 4, Orange, [Orange, other]));
            Assert.Null(GatheringOffer.After(31026, 4, other, [Orange, other]));
            Assert.Null(offer.Next(Bamboo.ItemId, Orange.ItemId, true, 2, [Orange, other]).Slot);
        }
    }

    [Fact]
    public void A_shared_point_needs_the_selected_job_and_an_ordinary_direct_discovery()
    {
        var offer = GatheringOffer.After(31026, 3, Orange, [Orange, Bamboo])!;
        bool Allows(LogEntry entry, GatheringDiscovery d, GatherPoint point)
            => GatheringBook.CanShare(entry, d, Site, offer, [point], 50, 120);
        Assert.True(Allows(Entry, Discovery, Point));
        Assert.True(Allows(Entry with { JobId = 16, OtherJobId = 17 }, Discovery, Point));
        Assert.False(Allows(Entry with { JobId = 16 }, Discovery, Point));
        Assert.False(Allows(Entry, Discovery, Point with { Tome = 100 }));
        Assert.True(GatheringBook.CanShare(Entry, Discovery, Site, offer, [Point with { Tome = 100 }], 50, 120, id => id == 100));
        foreach (var denied in new[] { Discovery with { NodeItemId = 7595 }, Discovery with { Collectable = true },
                    Discovery with { Level = 51 }, Discovery with { Perception = 121 }, Discovery with { QuestId = 10 } })
            Assert.False(Allows(Entry, denied, Point));
        foreach (var denied in new[] { Point with { PointId = 31027 }, Point with { BaseId = 233 },
                    Point with { ClassJobId = 16 }, Point with { TerritoryId = 138 }, Point with { Hidden = true },
                    Point with { Mask = 0 }, Point with { Level = 51 } })
            Assert.False(Allows(Entry, Discovery, denied));
    }
}
