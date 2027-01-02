using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Orders.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public sealed class RecoveryTests
{
    [Theory]
    [InlineData(false, 2)]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    public void Moving_old_items_from_newly_visible_pages_preserves_only_actual_gains_after_a_reload(bool hadNormal, int pages)
    {
        var saved = OrderCheckpoint.Capture(new Order { Lines = [new(Lumber, 6)] },
            new Dictionary<uint, int> { [Lumber] = 3 }, new Dictionary<uint, int> { [Lumber] = 1 },
            new Dictionary<uint, int>(), hadNormal, 8, DateTime.UnixEpoch, knownRetainers: [17]);
        saved.PremiumSaddlebag = false;
        saved.Exchanged[Lumber] = 1;
        var opened = new SaddlebagAddition(pages, new() { [Lumber] = 5, [Bow] = 6 }, new() { [Lumber] = 2 });
        var updated = saved.WithSaddlebag(opened);
        Assert.Equal(3, saved.All[Lumber]);
        Assert.Equal(1, saved.Hq[Lumber]);
        Assert.Same(saved.Exchanged, updated.Exchanged);
        Assert.Same(saved.SeenNewRetainers, updated.SeenNewRetainers);
        Assert.DoesNotContain(Bow, updated.All.Keys);
        var next = DalamudConfigJson.Reload(updated);
        Assert.True(next.Saddlebag);
        Assert.Equal(pages == 4, next.PremiumSaddlebag);

        // Two items were made before opening, one HQ. Moving all five old items changes neither gain.
        var all = new Dictionary<uint, int> { [Lumber] = 10 };
        var high = new Dictionary<uint, int> { [Lumber] = 4 };
        var result = Assert.Single(next.Compare(all, high, new Dictionary<uint, int>(), all, high));
        Assert.Equal(2, result.Gain);
        Assert.Equal(1, result.HighGain);
    }

    [Fact]
    public void The_first_resume_of_a_legacy_checkpoint_pins_its_pages_across_a_second_interruption()
    {
        var saved = new OrderCheckpoint(new Order(), new(), new(), new(), true, 8, DateTime.UnixEpoch);
        Assert.False(saved.PinPremium(null));
        Assert.True(saved.PinPremium(false));
        var next = DalamudConfigJson.Reload(saved);
        Assert.False(next.PinPremium(true));
        Assert.False(next.PremiumSaddlebag);
        Assert.Equal(2, Provenance.Core.Logic.Inventory.BagPage.ForRun(4, next.Saddlebag, next.PremiumSaddlebag));
    }

    [Fact]
    public void Checkpoints_keep_the_original_saddlebag_flag_and_optional_premium_page_state()
    {
        var old = new OrderCheckpoint(new Order(), new(), new(), new(), true, 8, DateTime.UnixEpoch);
        Assert.Null(DalamudConfigJson.Reload(old).PremiumSaddlebag);
        foreach (var premium in new[] { false, true })
        {
            var saved = DalamudConfigJson.Reload(old with { PremiumSaddlebag = premium });
            Assert.True(saved.Saddlebag);
            Assert.Equal(premium, saved.PremiumSaddlebag);
        }
    }

    // The test project compiles the saved Logic types, without the Dalamud plugin host.
    private sealed class OrderSettings
    {
        public Order Order { get; set; } = new();
        public ActionJournal Recovery { get; set; } = new();
        public Dictionary<ulong, OrderCheckpoint> InterruptedOrders { get; set; } = new();
        public OrderQueue OrderQueue { get; set; } = new();
    }

    [Fact]
    public void Dalamud_reload_keeps_each_characters_receipt_baseline_and_confirmed_slot_counts()
    {
        const ulong character = 0x1234_5678_89ab_cdef;
        var config = new OrderSettings { Recovery = { Enabled = true } };
        var purchase = new PendingAction(ActionKind.Purchase, Bow, 3, 10, 8, 100, Gil: 400);
        Assert.True(config.Recovery.TryRecord(character, purchase));
        config.Order.Add(TimedLog, 6, hq: false, source: SourcePreference.Gather);
        config.Order.Add(Lumber, 2);
        config.OrderQueue.Pending.Add(new Order { Name = "Another", Lines = [new(Lumber, 3)] });
        var preview = QueuePrep.Preview(config.Order, config.OrderQueue, false,
            o => Planner.Build(o, new FakeCatalog(), new Dictionary<uint, int>(), new PlannerOptions()))!;
        config.Order = preview.Apply(config.Order, config.OrderQueue)!;
        config.Order.Lines[0].TimedGathered = new() { [character] = 3, [44] = 1 };
        var saved = OrderCheckpoint.Capture(config.Order, new Dictionary<uint, int> { [Lumber] = 7 },
            new Dictionary<uint, int> { [Lumber] = 4 }, new Dictionary<uint, int> { [Lumber] = 2 }, true, 16,
            DateTime.UnixEpoch, config.OrderQueue.Prepared);
        saved.Timed = OrderCheckpoint.TimedFor(config.Order, character, id => id == TimedLog);
        config.InterruptedOrders.Add(character, saved);

        var loaded = DalamudConfigJson.Reload(config);
        Assert.True(loaded.Recovery.Enabled);
        Assert.Equal(purchase, loaded.Recovery.For(character));
        Assert.Null(loaded.Recovery.For(44));
        var checkpoint = loaded.InterruptedOrders[character];
        Assert.True(checkpoint.Matches(loaded.Order));
        Assert.True(loaded.OrderQueue.Prepared!.Matches(loaded.Order));
        Assert.True(checkpoint.Prepared!.Matches(loaded.Order));
        Assert.Equal(Lumber, Assert.Single(loaded.OrderQueue.Prepared.HqOnly));
        Assert.Equal(7, checkpoint.All[Lumber]);
        Assert.Equal(4, checkpoint.Hq[Lumber]);
        Assert.Equal(2, checkpoint.Retainers[Lumber]);
        Assert.True(checkpoint.Saddlebag);
        Assert.Equal(16u, checkpoint.Job);
        Assert.Equal(DateTime.UnixEpoch, checkpoint.StartedUtc);
        Assert.Equal(3, checkpoint.Timed[TimedLog]);
        Assert.Equal(1, loaded.Order.Lines[0].TimedGathered![44]);
        Assert.Equal(3, loaded.Order.Lines[0].TimedGathered![character]);
    }

    [Fact]
    public void A_pre_journal_config_keeps_the_order_and_queue_without_enabling_recovery()
    {
        var loaded = DalamudConfigJson.Read<OrderSettings>("""
            { "$type":"Provenance.Configuration, Provenance",
              "Order":{"Name":"Old", "Lines":[{"ItemId":42,"Quantity":3}]},
              "OrderQueue":{"Pending":[{"Name":"Next","Lines":[{"ItemId":23,"Quantity":5}]}]} }
            """);
        Assert.Equal("Old", loaded.Order.Name);
        Assert.Equal(3, Assert.Single(loaded.Order.Lines).Quantity);
        Assert.Equal("Next", Assert.Single(loaded.OrderQueue.Pending).Name);
        Assert.Null(loaded.OrderQueue.Prepared);
        Assert.Null(loaded.Order.PreparationId);
        Assert.DoesNotContain("\"PreparationId\"", DalamudConfigJson.Write(loaded));
        Assert.False(loaded.Recovery.Enabled);
        Assert.Empty(loaded.Recovery.Pending);
        Assert.Empty(loaded.InterruptedOrders);
    }

    [Fact]
    public void Replacing_an_order_requires_the_unchanged_order_that_the_player_saw()
    {
        var current = new Order { Name = "Current" };
        current.Add(Bow, 6);
        current.Lines[0].TimedGathered = new() { [21] = 3 };
        var shown = new OrderReplacement(current);
        Assert.True(shown.Matches(current));
        current.Name = "Edited";
        Assert.False(shown.Matches(current));
        current.Name = "Current";
        current.Lines[0].Quantity++;
        Assert.False(shown.Matches(current));
        current.Lines[0].Quantity--;
        Assert.False(shown.Matches(DalamudConfigJson.Reload(current)));
        current.Lines[0].TimedGathered![21]++;
        Assert.False(shown.Matches(current));
    }

    [Fact]
    public void An_older_combined_checkpoint_without_a_breakdown_still_requires_new_stock()
    {
        var empty = new Dictionary<uint, int>();
        var original = new Order { Name = "A + B", PreparationId = "saved-batch", Lines = [new(Lumber, 5)] };
        // This older format predates both the combined marker and the saved breakdown.
        var saved = new OrderCheckpoint(original, empty, empty, empty, false, 8, DateTime.UnixEpoch);
        var queue = new OrderQueue();
        var restored = saved.LoadOrder(queue)!;
        Assert.Null(queue.Prepared);
        Assert.True(saved.Matches(restored));
        var options = new PlannerOptions { CountOwnedTargets = queue.CountFinished(restored, true, saved) };
        Assert.Equal(5, Planner.Build(restored, new FakeCatalog(), new Dictionary<uint, int> { [Lumber] = 5 }, options)[Lumber]!.Crafts);
        restored.PreparationId = null;
        Assert.True(queue.CountFinished(restored, true, saved));
    }

    [Fact]
    public void Loading_a_checkpoint_gives_an_independent_order_and_never_recreates_missing_timed_credit()
    {
        var order = new Order { Name = "Imported" };
        order.Add(Bow, 6, 234, source: SourcePreference.Craft);
        var empty = new Dictionary<uint, int>();
        var saved = OrderCheckpoint.Capture(order, empty, empty, empty, false, 8, DateTime.UnixEpoch);
        var queue = new OrderQueue();
        var loaded = saved.LoadOrder(queue);
        Assert.NotNull(loaded);
        Assert.True(saved.Matches(loaded));
        loaded.Lines[0].Quantity++;
        Assert.Equal(6, saved.Original.Lines[0].Quantity);
        saved.Timed[Bow] = 3;
        Assert.Null(saved.LoadOrder(queue));
        // The run had finished it: it is loaded as done, so its credit isn't missed.
        saved.NoteFinished([Bow], new Order());
        Assert.True(saved.LoadOrder(queue)!.Lines[0].Done);
    }

    [Theory]
    [InlineData(4, 11, 4)]
    [InlineData(17, 18, 4)]
    [InlineData(4, 6, 9)]
    [InlineData(17, 22, 0)]
    public void Replanning_a_mixed_target_counts_only_gains_beyond_the_restock_share(int before, int now, int left)
    {
        var order = new Order();
        order.Add(Bow, 5, hq: false);
        order.Add(Bow, 10, hq: false, mode: OrderMode.RestockTo);
        var options = new PlannerOptions { TargetGained = (_, _) => now - before };
        var owned = new Dictionary<uint, int> { [Bow] = now };
        Assert.Equal(left, Planner.Build(order, new FakeCatalog(), owned, options)[Bow]!.Crafts);
    }

    [Fact]
    public void Confirmed_exchanges_survive_a_deposit_and_reload_without_crediting_a_newly_seen_stack()
    {
        var order = new Order();
        order.Add(Lumber, 4, hq: false);
        static Dictionary<uint, int> Stock(int n) => new() { [Lumber] = n };
        var saved = OrderCheckpoint.Capture(order, Stock(8), Stock(0), Stock(3), false, 8, DateTime.UnixEpoch);
        int Gain(OrderCheckpoint record, int held, int retainer)
            => Assert.Single(record.Compare(Stock(held), Stock(0), Stock(retainer), Stock(held), Stock(0))).Gain;
        // Same snapshots, first without a receipt and then after the purchased unit was deposited.
        Assert.Equal(0, Gain(saved, 9, 4));
        StockGains.CreditExchange(saved.Exchanged, Lumber, 1);
        var restored = DalamudConfigJson.Reload(saved);
        Assert.Equal(1, Gain(restored, 9, 4));
        Assert.Equal(1, Gain(restored, 12, 7));
        Assert.Equal(1, Gain(restored, 9, 3));
        Assert.Equal(0, Gain(restored, 8, 3));
        Assert.Equal(0, Assert.Single(restored.Compare(Stock(9), Stock(0), Stock(4), Stock(9), Stock(0))).HighGain);
        StockGains.CreditExchange(restored.Exchanged, Lumber, 2);
        Assert.Equal(3, Gain(restored, 11, 6));
        Assert.Equal(2, Gain(restored, 10, 5));
        Assert.Empty(OrderCheckpoint.Capture(order, Stock(8), Stock(0), Stock(3), false, 8, DateTime.UnixEpoch).Exchanged);
    }

    [Fact]
    public void After_a_reload_items_put_in_a_retainer_known_at_the_start_still_count()
    {
        var order = new Order();
        order.Add(Lumber, 4, hq: false);
        static Dictionary<uint, int> Stock(int n) => new() { [Lumber] = n };
        static Dictionary<ulong, IReadOnlyDictionary<uint, int>> Retainers(int known, int later) => new()
            { [1] = Stock(known), [2] = Stock(later) };
        var saved = OrderCheckpoint.Capture(order, Stock(8), Stock(0), Stock(3), false, 8, DateTime.UnixEpoch, knownRetainers: [1]);
        var restored = DalamudConfigJson.Reload(saved);
        Assert.Equal([1ul], restored.KnownRetainers);
        Assert.NotNull(saved.SeenNewRetainers);
        int Gain(OrderCheckpoint record, int held, int known, int later)
            => Assert.Single(record.Compare(Stock(held), Stock(0), Stock(known + later), Stock(held), Stock(0),
                Retainers(known, later))).Gain;
        Assert.Equal(2, Gain(restored, 10, 5, 0)); // 2 made, then deposited with the known retainer.
        Assert.Equal(0, Gain(restored, 10, 3, 2)); // A retainer first seen after the start.
        // A retainer first seen after the start with 2 old ones, taken out before the reload: still no gain.
        saved.Observe(2, Stock(2));
        saved.Observe(1, Stock(9)); // Known at the start: not noted.
        Assert.False(saved.SeenNewRetainers!.ContainsKey(1));
        var reloaded = DalamudConfigJson.Reload(saved);
        Assert.Equal(0, Gain(reloaded, 10, 3, 0));
        // A checkpoint saved before retainers were remembered keeps the cautious rule.
        Assert.Equal(0, Gain(OrderCheckpoint.Capture(order, Stock(8), Stock(0), Stock(3), false, 8, DateTime.UnixEpoch), 10, 5, 0));
    }

    [Fact]
    public void After_a_reload_gear_the_run_put_in_the_armoury_chest_still_counts()
    {
        var order = new Order { Lines = [new OrderLine(Bow, 2)] };
        var none = new Dictionary<uint, int>();
        static Dictionary<(uint, bool), int> Chest(int all, int hq) => new() { [(Bow, false)] = all, [(Bow, true)] = hq };
        var saved = DalamudConfigJson.Reload(OrderCheckpoint.Capture(order, none, none, none, false, 8, DateTime.UnixEpoch, gear: Chest(1, 0)));

        // One was there before the run; one more came since.
        var found = saved.Compare(none, none, none, none, none, gear: Chest(2, 1));
        var item = Assert.Single(found);
        Assert.Equal((1, 1, 1, 1), (item.Gain, item.HighGain, item.Counted, item.CountedHigh));
        Assert.True(new RecoveryPreview(saved, found, 8, 0, new() { StockInventory = true }, new()).CanResume);
        // The player's own piece, only moved from the bags into the chest, is no gain.
        var held = new Dictionary<uint, int> { [Bow] = 1 };
        var moved = OrderCheckpoint.Capture(order, held, none, none, false, 8, DateTime.UnixEpoch, gear: Chest(0, 0));
        Assert.Equal(0, Assert.Single(moved.Compare(none, none, none, none, none, gear: Chest(1, 0))).Gain);

        // One saved before the chest was noted counts the bags alone, as it did.
        var older = DalamudConfigJson.Reload(OrderCheckpoint.Capture(order, none, none, none, false, 8, DateTime.UnixEpoch));
        Assert.Null(older.GearAtStart());
        Assert.Equal(0, Assert.Single(older.Compare(none, none, none, none, none, gear: Chest(2, 1))).Gain);
    }

    [Fact]
    public void An_item_added_after_a_resume_starts_from_what_is_held_then()
    {
        var saved = new Dictionary<uint, int> { [Bow] = 0 };
        var now = new Dictionary<uint, int> { [Bow] = 2, [Lumber] = 7 };
        var start = StockGains.OthersFromNow(saved, now, saved.ContainsKey);
        var none = new Dictionary<uint, int>();
        var gains = new StockGains(start, none, now, none);
        Assert.Equal(2, gains.Of(Bow, false)); // made before the interruption
        Assert.Equal(0, gains.Of(Lumber, false)); // the player's own
        Assert.Equal(1, (gains with { NowAll = new Dictionary<uint, int> { [Bow] = 2, [Lumber] = 8 } }).Of(Lumber, false));
    }

    [Fact]
    public void Make_again_after_an_interruption_is_a_change_of_the_order()
    {
        var order = new Order { Name = "A", Lines = [new OrderLine(Bow, 2), new OrderLine(Lumber, 3)] };
        var none = new Dictionary<uint, int>();
        var saved = OrderCheckpoint.Capture(order, none, none, none, false, 8, DateTime.UnixEpoch);
        var open = order.OpenAmounts();
        order.MarkDone(complete: false, gained: id => id == Bow ? 2 : 1);
        saved.NoteFinished(open.Keys, order);
        saved = DalamudConfigJson.Reload(saved);
        Assert.True(saved.Matches(order));
        Assert.False(saved.MadeAgain(order));

        // The two bows made count as this run's gain: resumed, it would make none.
        order.Lines[0].MakeAgain();
        Assert.False(saved.Matches(order));
        Assert.True(saved.MadeAgain(order));

        // Taken back, the run can be resumed on this very order.
        saved.TakeBackMakeAgain(order);
        Assert.Equal([true, false], order.Lines.Select(l => l.Done));
        Assert.True(saved.Matches(order));

        // Loaded again, the order is as the run left it: the bows done, the lumber open.
        var loaded = saved.LoadOrder(new OrderQueue())!;
        Assert.Equal([true, false], loaded.Lines.Select(l => l.Done));
        Assert.True(saved.Matches(loaded));

        // Another order is no Make again, and an older checkpoint knows nothing of it.
        order.Lines[1].Quantity = 4;
        Assert.False(saved.MadeAgain(order));
        var older = OrderCheckpoint.Capture(new Order { Name = "A", Lines = [new OrderLine(Bow, 2)] }, none, none, none, false, 8, DateTime.UnixEpoch);
        Assert.True(older.Matches(new Order { Name = "A", Lines = [new OrderLine(Bow, 2)] }));
    }

    [Fact]
    public void The_checkpoint_keeps_only_ordered_items_and_cannot_replay_an_edited_recipe()
    {
        var order = new Order { Name = "Example" };
        order.Add(Bow, 6, 234, true, source: SourcePreference.Craft);
        order.Lines[0].TimedGathered = new() { [21] = 3 };
        var all = new Dictionary<uint, int> { [Bow] = 7, [901] = 99 };
        var hq = new Dictionary<uint, int> { [Bow] = 4, [901] = 9 };
        var retainers = new Dictionary<uint, int> { [Bow] = 2 };
        var saved = OrderCheckpoint.Capture(order, all, hq, retainers, true, 8, DateTime.UnixEpoch);
        Assert.True(saved.Matches(order));
        Assert.Single(saved.All);
        Assert.Single(saved.Hq);
        Assert.Null(saved.Original.Lines[0].TimedGathered);
        all[Bow] = 10;
        hq[Bow] = 8;
        retainers[Bow] = 1;
        var evidence = Assert.Single(saved.Compare(all, hq, retainers, all, hq));
        Assert.Equal(3, evidence.Gain);
        Assert.Equal(3, evidence.HighGain);
        Assert.Equal(7, saved.All[Bow]);
        order.Lines[0].RecipeId++;
        Assert.False(saved.Matches(order));
        Assert.Equal(234u, saved.Original.Lines[0].RecipeId);
        order.Lines[0].RecipeId--;
        order.Lines[0].Mode = OrderMode.RestockTo;
        Assert.False(saved.Matches(order));
    }

    [Fact]
    public void An_unconfirmed_action_cannot_be_overwritten_or_resolved_on_a_different_character()
    {
        var journal = new ActionJournal();
        var purchase = new PendingAction(ActionKind.Purchase, Bow, 3, 10, 8, 100, Gil: 400);
        Assert.False(journal.Enabled);
        journal.Enabled = true;
        Assert.False(journal.TryRecord(0, purchase));
        Assert.True(journal.TryRecord(21, purchase));
        Assert.False(journal.TryRecord(21, purchase with { Before = 12 }));
        Assert.False(journal.Resolve(20, purchase));
        Assert.False(journal.Resolve(21, purchase with { }));
        Assert.Same(purchase, journal.For(21));
        Assert.Null(journal.For(20));
        Assert.True(journal.Resolve(21, purchase));
        Assert.Null(journal.For(21));
    }

    [Fact]
    public void A_delivery_waiting_for_the_button_requires_the_same_live_entry_and_character()
    {
        var journal = new ActionJournal { Enabled = true };
        var staged = new PendingAction(ActionKind.Delivery, Bow, 1, 5, 9, 100, Source: 1, Used: 2, Reset: 120);
        Assert.True(journal.TryRecord(21, staged));
        Assert.True(journal.IsPending(21, staged));
        Assert.False(journal.IsPending(22, staged));
        Assert.False(DalamudConfigJson.Reload(journal).IsPending(21, staged));
        Assert.True(journal.Resolve(21, staged));
        Assert.True(journal.TryRecord(21, staged with { }));
        Assert.False(journal.IsPending(21, staged));
    }

    [Fact]
    public void A_full_balance_change_is_evidence_only_and_never_blindly_clears_a_previous_purchase()
    {
        var journal = new ActionJournal { Enabled = true };
        var purchase = new PendingAction(ActionKind.Purchase, Bow, 3, 10, 8, 100, Gil: 400);
        Assert.True(journal.TryRecord(21, purchase));
        Assert.False(purchase.MatchesCount(12));
        Assert.True(purchase.MatchesCount(13));
        Assert.False(purchase.MatchesCount(14));
        Assert.Same(purchase, journal.For(21));
    }

    [Theory]
    [InlineData(ActionKind.Company)]
    [InlineData(ActionKind.Delivery)]
    public void Hand_ins_need_the_original_allowance_and_the_exact_quantity_change(ActionKind kind)
    {
        var action = new PendingAction(kind, Bow, 3, 10, 8, 100, Reset: 120);
        Assert.False(action.MatchesCount(13));
        Assert.True(action.MatchesCount(7));
        Assert.True(action.SameAllowance(119));
        Assert.False(action.SameAllowance(120));
        Assert.False(action.SameAllowance(0));
    }

    [Fact]
    public void Officer_evidence_requires_the_same_company_job_quantity_item_and_allowance()
    {
        var row = new PendingAction(ActionKind.Company, Bow, 3, 5, 9, 100, Source: 1, RequestJob: 8, Reset: 120);
        Assert.Equal(RequestEvidence.Open, row.Officer(1, 120, 8, Bow, 3));
        Assert.Equal(RequestEvidence.Changed, row.Officer(2, 120, 8, Bow, 3));
        Assert.Equal(RequestEvidence.Changed, row.Officer(1, 120, 9, Bow, 3));
        Assert.Equal(RequestEvidence.Changed, row.Officer(1, 120, 8, Bow + 1, 3));
        Assert.Equal(RequestEvidence.Changed, row.Officer(1, 120, 8, Bow, 2));
        Assert.Equal(RequestEvidence.Reset, row.Officer(1, 121, 8, Bow, 3));
    }

    [Fact]
    public void Weekly_evidence_checks_the_count_even_if_a_rank_up_changed_the_request()
    {
        var action = new PendingAction(ActionKind.Delivery, Bow, 1, 5, 9, 100, Source: 1, Used: 2, Reset: 120);
        Assert.Equal(RequestEvidence.Open, action.Client(2, true));
        Assert.Equal(RequestEvidence.Counted, action.Client(3, false));
        Assert.Equal(RequestEvidence.Changed, action.Client(2, false));
        Assert.Equal(RequestEvidence.Unknown, action.Client(1, true));
    }

    [Fact]
    public void Approval_expires_if_the_job_budget_counts_order_or_settings_changed()
    {
        var order = new Order();
        order.Add(Bow, 6);
        var all = new Dictionary<uint, int> { [Bow] = 2 };
        var hq = new Dictionary<uint, int>();
        var retainers = new Dictionary<uint, int>();
        var checkpoint = OrderCheckpoint.Capture(order, all, hq, retainers, false, 8, DateTime.UnixEpoch);
        var reviewed = new RecoveryPreview(checkpoint, checkpoint.Compare(all, hq, retainers, all, hq), 8, 1000, new() { StockInventory = true }, new());
        Assert.True(reviewed.Accepts(reviewed with { }, order));
        Assert.False(reviewed.Accepts(null, order));
        Assert.False(reviewed.Accepts(reviewed with { Budget = 0 }, order));
        Assert.False(reviewed.Accepts(reviewed with { Job = 9 }, order));
        foreach (var settings in new[]
        {
            reviewed.Settings with { CountFinishedItems = true },
            reviewed.Settings with { StockInventory = false },
            reviewed.Settings with { StockSaddlebag = true },
            reviewed.Settings with { StockRetainers = true },
        })
            Assert.False(reviewed.Accepts(reviewed with { Settings = settings }, order));
        Assert.False(reviewed.Accepts(reviewed with { Saved = checkpoint with { } }, order));
        all[Bow]++;
        Assert.False(reviewed.Accepts(reviewed with { Items = checkpoint.Compare(all, hq, retainers, all, hq) }, order));
        order.Lines[0].Quantity++;
        Assert.False(reviewed.Accepts(reviewed, order));
    }

    [Fact]
    public void An_exchange_counts_received_units_while_an_appraisal_takes_one_collectable()
    {
        var exchange = new PendingAction(ActionKind.Exchange, Bow, 6, 8, 8, 100);
        Assert.True(exchange.MatchesCount(14));
        Assert.False(exchange.MatchesCount(10));
        var appraisal = new PendingAction(ActionKind.Appraisal, Bow, 1, 4, 8, 100);
        Assert.True(appraisal.MatchesCount(3));
        Assert.False(appraisal.MatchesCount(5));
    }

    [Fact]
    public void Five_bought_targets_never_restart_if_inventory_is_ignored_or_the_gains_are_hidden()
    {
        var order = new Order();
        order.Add(Bow, 5, hq: false, source: SourcePreference.Buy);
        var empty = new Dictionary<uint, int>();
        var all = new Dictionary<uint, int> { [Bow] = 5 };
        var checkpoint = OrderCheckpoint.Capture(order, empty, empty, empty, true, 8, DateTime.UnixEpoch);
        var off = new RecoveryPreview(checkpoint, checkpoint.Compare(all, empty, empty, empty, empty), 8, 1000, new(), new());
        Assert.False(off.CanResume);
        Assert.False(off.Accepts(off, order));
        var on = off with { Settings = new() { StockInventory = true } };
        Assert.False(on.CanResume);
        var visible = on with { Items = checkpoint.Compare(all, empty, empty, all, empty) };
        Assert.True(visible.Accepts(visible, order));
        Assert.False(visible.Accepts(on, order));
        Assert.False((on with { Items = checkpoint.Compare(all, all, empty, all, empty) }).CanResume);
        Assert.False((off with { Items = checkpoint.Compare(all, empty, empty, all, empty) }).CanResume);
    }

    [Fact]
    public void A_reloaded_favourite_must_not_replay_timed_gathering_after_losing_this_characters_credit()
    {
        var order = new Order();
        order.Add(Bow, 5, hq: false, source: SourcePreference.Gather);
        var empty = new Dictionary<uint, int>();
        var all = new Dictionary<uint, int> { [Bow] = 3 };
        var checkpoint = OrderCheckpoint.Capture(order, empty, empty, empty, false, 16, DateTime.UnixEpoch);
        var settings = new PlanningSettings { StockInventory = true };
        var held = checkpoint.Compare(all, empty, empty, all, empty);

        Dictionary<uint, long> Current() => OrderCheckpoint.TimedFor(order, 21, _ => true);
        checkpoint.Timed = Current();
        // Bags changed just before a crash, but no confirmed slot credit reached the save.
        Assert.False(new RecoveryPreview(checkpoint, held, 16, 0, settings, Current()).CanResume);

        order.Lines[0].TimedGathered = new() { [21] = 3, [44] = 2 };
        checkpoint.Timed = Current();
        var reviewed = new RecoveryPreview(checkpoint, held, 16, 0, settings, Current());
        Assert.True(reviewed.Accepts(reviewed, order));
        order.Lines[0].TimedGathered = new() { [44] = 3 };
        var reloaded = reviewed with { Timed = Current() };
        Assert.False(reloaded.CanResume);
        Assert.False(reviewed.Accepts(reloaded, order));
        // Even if those three have since left the bags, the planner still needs the original slot credit.
        Assert.False((reloaded with { Items = checkpoint.Compare(empty, empty, empty, empty, empty) }).CanResume);
    }

    [Fact]
    public void Timed_gathering_that_was_finished_does_not_keep_the_rest_from_being_resumed()
    {
        var order = new Order { Lines = [new OrderLine(TimedLog, 5, hq: false), new OrderLine(Bow, 2, hq: false, mode: OrderMode.RestockTo)] };
        var empty = new Dictionary<uint, int>();
        var checkpoint = OrderCheckpoint.Capture(order, empty, empty, empty, false, 16, DateTime.UnixEpoch);
        order.Lines[0].TimedGathered = new() { [21] = 5 };
        // The plan leaves out what is done.
        Dictionary<uint, long> Current() => OrderCheckpoint.TimedFor(order, 21, id => id == TimedLog && order.Wants(id));
        checkpoint.Timed = Current();
        var open = order.OpenAmounts();
        order.MarkDone(complete: true);
        checkpoint.NoteFinished(open.Keys, order);
        var held = checkpoint.Compare(new Dictionary<uint, int> { [TimedLog] = 5 }, empty, empty, new Dictionary<uint, int> { [TimedLog] = 5 }, empty);
        var preview = new RecoveryPreview(checkpoint, held, 16, 0, new() { StockInventory = true }, Current());
        Assert.True(preview.CanResume);
        // Also while it is still looked at as a material of the rest.
        Assert.True((preview with { Timed = new() { [TimedLog] = 0 } }).CanResume);
        // What isn't finished still has to match.
        checkpoint.Finished = [];
        Assert.False(preview.CanResume);
    }

    [Fact]
    public void Normal_gains_on_an_item_also_ordered_as_HQ_must_not_trigger_duplicate_crafts()
    {
        var order = new Order();
        order.Add(Bow, 10, hq: true, mode: OrderMode.RestockTo);
        order.Add(Bow, 5, hq: false);
        var empty = new Dictionary<uint, int>();
        var hq = new Dictionary<uint, int> { [Bow] = 10 };
        var all = new Dictionary<uint, int> { [Bow] = 13 };
        var checkpoint = OrderCheckpoint.Capture(order, hq, hq, empty, false, 8, DateTime.UnixEpoch);
        var reviewed = new RecoveryPreview(checkpoint, checkpoint.Compare(all, hq, empty, all, hq), 8, 0,
            new() { StockInventory = true }, new());
        Assert.False(reviewed.Accepts(reviewed, order));
        Assert.False(reviewed.CanResume);
    }
}
